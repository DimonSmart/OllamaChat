using ChatClient.Domain.Models;
using ChatClient.Api.Services.ToDot;

namespace ChatClient.Api.Client.Services.Agentic;

public enum ManagedChatRunStatus
{
    Running,
    WaitingForUser,
    Completed,
    Failed,
    Canceled,
    WaitingForDependency
}

public enum ChatRunStartStatus
{
    Accepted,
    Busy,
    NotFound
}

public sealed record ChatRunStartResult(ChatRunStartStatus Status, Guid? RunId = null);

public sealed record ManagedChatRunSnapshot(
    Guid RunId,
    Guid ChatId,
    ManagedChatRunStatus Status,
    string? Result = null,
    string? Error = null);

public sealed record ManagedChatWaitResult(ManagedChatRunSnapshot Run, bool TimedOut);

public sealed record ManagedChatMessageSnapshot(
    string Role,
    string Content,
    string? Source = null);

public sealed record ManagedChatSnapshot(
    Guid ChatId,
    string Title,
    Guid? ParentChatId,
    OpenChatStatus Status,
    ManagedChatRunStatus? RunStatus = null);

public sealed class ChatManagementException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

internal sealed class ManagedChatRun
{
    private readonly object gate = new();
    private ManagedChatRunStatus status = ManagedChatRunStatus.Running;
    private string? result;
    private string? error;
    private bool cancelRequested;

    public ManagedChatRun(Guid chatId, IReadOnlySet<Guid> baselineMessageIds)
    {
        RunId = Guid.NewGuid();
        ChatId = chatId;
        BaselineMessageIds = baselineMessageIds;
    }

    public Guid RunId { get; }
    public Guid ChatId { get; }
    public IReadOnlySet<Guid> BaselineMessageIds { get; }
    public TaskCompletionSource<ManagedChatRunSnapshot> Completion { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool CancelRequested
    {
        get { lock (gate) return cancelRequested; }
    }

    public ManagedChatRunSnapshot Snapshot()
    {
        lock (gate)
            return new ManagedChatRunSnapshot(RunId, ChatId, status, result, error);
    }

    public void MarkRunning()
    {
        lock (gate)
        {
            if (!IsTerminal(status))
                status = ManagedChatRunStatus.Running;
        }
    }

    public void MarkWaiting()
    {
        lock (gate)
        {
            if (!IsTerminal(status))
                status = ManagedChatRunStatus.WaitingForUser;
        }
    }

    public void RequestCancellation()
    {
        lock (gate)
            cancelRequested = true;
    }

    public bool Complete(ManagedChatRunStatus terminalStatus, string? finalResult, string? finalError)
    {
        ManagedChatRunSnapshot snapshot;
        lock (gate)
        {
            if (IsTerminal(status))
                return false;
            status = terminalStatus;
            result = finalResult;
            error = finalError;
            snapshot = new ManagedChatRunSnapshot(RunId, ChatId, status, result, error);
        }

        Completion.TrySetResult(snapshot);
        return true;
    }

    public static bool IsTerminal(ManagedChatRunStatus value) =>
        value is ManagedChatRunStatus.Completed or ManagedChatRunStatus.Failed or ManagedChatRunStatus.Canceled;
}

public sealed partial class ChatManager
{
    public const int MaximumOpenChats = 24;
    public const int MaximumRetainedRuns = 128;
    public const int MaximumWaitSeconds = 60;
    public const int MaximumReturnedMessages = 20;
    private const int MaximumReturnedMessageCharacters = 4000;

    private readonly object managedRunsGate = new();
    private readonly Dictionary<Guid, ManagedChatRun> managedRuns = [];
    private readonly Queue<Guid> terminalManagedRuns = [];
    private readonly Dictionary<Guid, Dictionary<Guid, int>> waitEdges = [];
    private readonly object stateSignalGate = new();
    private TaskCompletionSource stateSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void SignalRunStateChanged()
    {
        lock (stateSignalGate)
        {
            var previous = stateSignal;
            stateSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }

    internal Task NextStateChange()
    {
        lock (stateSignalGate)
            return stateSignal.Task;
    }

    private bool IsHumanPaused(Guid chatId)
    {
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(chatId);
        while (pending.TryPop(out var current))
        {
            if (!visited.Add(current))
                continue;
            if (GetSession(current)?.Status == OpenChatStatus.WaitingForUser)
                return true;
            lock (managedRunsGate)
                if (waitEdges.TryGetValue(current, out var targets))
                    foreach (var target in targets.Keys)
                        pending.Push(target);
        }
        return false;
    }

    public ManagedChatSnapshot? GetManagedChatSnapshot(Guid chatId)
    {
        var session = GetSession(chatId);
        if (session is null)
            return null;

        var run = GetActiveRunSnapshot(chatId);
        return new ManagedChatSnapshot(session.Id, session.Title, session.ParentChatId, session.Status, run?.Status);
    }

    public ManagedChatRunSnapshot? GetActiveRunSnapshot(Guid chatId)
    {
        var session = GetSession(chatId);
        if (session is null)
            return null;
        ManagedChatRun? run;
        lock (session.Gate)
            run = session.ActiveRun;
        return run is null ? null : SnapshotRun(run);
    }

    public IReadOnlyList<ManagedChatMessageSnapshot>? GetManagedChatMessages(Guid chatId, int limit)
    {
        var session = GetSession(chatId);
        if (session is null)
            return null;

        var safeLimit = Math.Clamp(limit, 1, MaximumReturnedMessages);
        return session.Runtime.GetMessageSnapshot()
            .Where(static message => !message.IsStreaming)
            .TakeLast(safeLimit)
            .Select(static message => new ManagedChatMessageSnapshot(
                message.Role.ToString(),
                Truncate(message.Content),
                message.Role == AppChatRole.User &&
                (message.AgentId?.StartsWith("chat:", StringComparison.OrdinalIgnoreCase) == true || message.AgentId?.StartsWith("timer:", StringComparison.OrdinalIgnoreCase) == true)
                    ? message.AgentName
                    : message.Role == AppChatRole.Assistant
                        ? message.AgentName
                        : null))
            .ToArray();
    }

    public ChatRunStartResult StartMessageRun(Guid callerChatId, Guid targetChatId, string message, bool recallMemory = false)
    {
        if (callerChatId == targetChatId)
            throw new ChatManagementException("SelfOperation", "A chat cannot send a message to itself through Chat Management.");
        if (string.IsNullOrWhiteSpace(message))
            throw new ChatManagementException("MessageRequired", "Provide a non-empty message.");

        var caller = GetSession(callerChatId)
            ?? throw new ChatManagementException("CallerUnavailable", "The calling chat is no longer open.");
        return StartManagedMessage(callerChatId, caller.Title, targetChatId, message, recallMemory);
    }

    internal Guid? TryStartToDotResult(Guid toDotId, Guid topicId, string topicTitle, ToDotDeliveryMessage message)
    {
        if (GetSession(toDotId)?.Runtime.IsToDotRoot != true)
            return null;
        return StartManagedMessage(topicId, topicTitle, toDotId, message.Content, toDotDelivery: message.Metadata).RunId;
    }

    internal ChatRunStartResult StartToDotRequest(Guid toDotId, Guid topicId, ToDotDeliveryMessage message, bool recallMemory)
    {
        if (GetSession(toDotId) is not { } caller || !caller.Runtime.IsToDotRoot)
            return new ChatRunStartResult(ChatRunStartStatus.NotFound);
        return StartManagedMessage(toDotId, caller.Title, topicId, message.Content, recallMemory, message.Metadata);
    }

    private ChatRunStartResult StartManagedMessage(Guid callerChatId, string callerTitle, Guid targetChatId, string message, bool recallMemory = false,
        ToDotDeliveryMetadata? toDotDelivery = null)
    {
        var target = GetSession(targetChatId);
        if (target is null)
            return new ChatRunStartResult(ChatRunStartStatus.NotFound);

        ManagedChatRun run;
        Task operation;
        lock (target.Gate)
        {
            if (target.Closing is not null)
                return new ChatRunStartResult(ChatRunStartStatus.NotFound);
            if (target.ActiveRun is not null ||
                target.Operation is { IsCompleted: false } ||
                target.Cancellation is { IsCompleted: false } ||
                target.Runtime.IsAnswering ||
                target.Runtime.PendingToolApproval is not null)
                return new ChatRunStartResult(ChatRunStartStatus.Busy);

            var baseline = target.Runtime.GetMessageSnapshot().Select(static item => item.Id).ToHashSet();
            run = new ManagedChatRun(targetChatId, baseline);
            target.ActiveRun = run;
            try
            {
                operation = StartOperationLocked(
                    target,
                    token => target.Runtime.SendFromChatAsync(
                        toDotDelivery is null ? message.Trim() : message,
                        callerChatId,
                        callerTitle,
                        token, recallMemory, toDotDelivery),
                    default,
                    allowManagedRun: true);
            }
            catch
            {
                target.ActiveRun = null;
                throw;
            }
        }

        RegisterRun(run);
        _ = ObserveRunOperationAsync(run, target, operation);
        return new ChatRunStartResult(ChatRunStartStatus.Accepted, run.RunId);
    }

    public ManagedChatRunSnapshot? GetManagedRunSnapshot(Guid runId)
    {
        ManagedChatRun? run;
        lock (managedRunsGate)
            managedRuns.TryGetValue(runId, out run);
        return run is null ? null : SnapshotRun(run);
    }

    public async Task<ManagedChatWaitResult> WaitForManagedRunAsync(
        Guid callerChatId,
        Guid runId,
        int timeoutSeconds,
        CancellationToken cancellationToken = default,
        bool waitForCompletion = false)
    {
        var run = GetRunRequired(runId);
        EnsureNotSelf(callerChatId, run.ChatId, "wait for");
        var timeout = Math.Clamp(timeoutSeconds, 0, MaximumWaitSeconds);
        var current = SnapshotRun(run);
        if (ManagedChatRun.IsTerminal(current.Status) ||
            (!waitForCompletion && current.Status == ManagedChatRunStatus.WaitingForUser) ||
            timeout == 0)
            return new ManagedChatWaitResult(current, false);

        var caller = GetSession(callerChatId);
        AddWaitEdge(callerChatId, run.ChatId);
        if (caller is not null)
            Interlocked.Increment(ref caller.DependencyWaits);
        SignalRunStateChanged();
        var remaining = TimeSpan.FromSeconds(timeout);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var changed = NextStateChange();
                current = SnapshotRun(run);
                if (ManagedChatRun.IsTerminal(current.Status) ||
                    (!waitForCompletion && current.Status == ManagedChatRunStatus.WaitingForUser))
                    return new ManagedChatWaitResult(current, false);

                var paused = waitForCompletion && IsHumanPaused(run.ChatId);
                if (!paused && remaining <= TimeSpan.Zero)
                    return new ManagedChatWaitResult(current, true);

                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                var next = Task.WhenAny(changed, run.Completion.Task);
                if (paused)
                    await next.WaitAsync(cancellationToken).ConfigureAwait(false);
                else
                {
                    try
                    {
                        await next.WaitAsync(remaining, cancellationToken).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        remaining = TimeSpan.Zero;
                    }
                    remaining -= System.Diagnostics.Stopwatch.GetElapsedTime(started);
                }
            }
        }
        finally
        {
            RemoveWaitEdge(callerChatId, run.ChatId);
            if (caller is not null)
                Interlocked.Decrement(ref caller.DependencyWaits);
            SignalRunStateChanged();
        }
    }

    public async Task<ManagedChatRunSnapshot> CancelManagedRunAsync(
        Guid callerChatId,
        Guid runId)
    {
        var run = GetRunRequired(runId);
        EnsureNotSelf(callerChatId, run.ChatId, "cancel");
        var session = GetSession(run.ChatId);
        if (session is null)
            return run.Snapshot();

        Task cancellation;
        lock (session.Gate)
        {
            var current = run.Snapshot();
            if (ManagedChatRun.IsTerminal(current.Status) ||
                !ReferenceEquals(session.ActiveRun, run))
                return current;

            cancellation = CancelSessionLocked(session);
        }

        await cancellation.ConfigureAwait(false);
        return run.Snapshot();
    }

    public async Task CloseManagedChatAsync(Guid callerChatId, Guid targetChatId)
    {
        if (callerChatId == targetChatId)
            throw new ChatManagementException("SelfOperation", "A chat cannot close itself through Chat Management.");

        Task closing;
        lock (gate)
        {
            if (!sessions.TryGetValue(targetChatId, out var session))
                throw new ChatManagementException("ChatNotFound", "The requested chat is not open.");

            lock (session.Gate)
            {
                if (session.Closing is not null)
                {
                    closing = session.Closing;
                }
                else
                {
                    if (session.ActiveRun is not null ||
                        session.Operation is { IsCompleted: false } ||
                        session.Cancellation is { IsCompleted: false } ||
                        session.Runtime.IsAnswering ||
                        session.Runtime.PendingToolApproval is not null ||
                        session.Elicitation.Pending.Count != 0)
                        throw new ChatManagementException("Busy", "Stop the chat's current run before closing it.");

                    closing = session.Closing = Task.Run(() => CloseCoreAsync(session));
                }
            }
        }

        await closing.ConfigureAwait(false);
    }

    private ManagedChatRun GetRunRequired(Guid runId)
    {
        lock (managedRunsGate)
            return managedRuns.TryGetValue(runId, out var run)
                ? run
                : throw new ChatManagementException("RunNotFound", "The requested run is not available.");
    }

    private ManagedChatRunSnapshot SnapshotRun(ManagedChatRun run)
    {
        var snapshot = run.Snapshot();
        if (snapshot.Status == ManagedChatRunStatus.Running)
        {
            var status = GetSession(run.ChatId)?.Status;
            if (status == OpenChatStatus.WaitingForUser)
                return snapshot with { Status = ManagedChatRunStatus.WaitingForUser };
            if (status == OpenChatStatus.WaitingForDependency)
                return snapshot with { Status = ManagedChatRunStatus.WaitingForDependency };
        }
        return snapshot;
    }

    private void RegisterRun(ManagedChatRun run)
    {
        lock (managedRunsGate)
            managedRuns.Add(run.RunId, run);
    }

    private async Task ObserveRunOperationAsync(
        ManagedChatRun run,
        ManagedChatSession session,
        Task operation)
    {
        try
        {
            await operation.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            run.RequestCancellation();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Managed chat run {RunId} failed.", run.RunId);
            CompleteManagedRun(run, session, ManagedChatRunStatus.Failed, null, "Agent run failed.");
            return;
        }

        if (run.CancelRequested)
        {
            CompleteManagedRun(run, session, ManagedChatRunStatus.Canceled, null, null);
            return;
        }

        if (session.Runtime.PendingToolApproval is not null || session.Elicitation.Pending.Count != 0)
        {
            run.MarkWaiting();
            SignalRunStateChanged();
            return;
        }

        if (session.Runtime.RequiresReset)
        {
            CompleteManagedRun(run, session, ManagedChatRunStatus.Failed, null, "Agent run failed.");
            return;
        }

        var final = session.Runtime.GetMessageSnapshot()
            .Where(message =>
                !message.IsStreaming &&
                message.Role == AppChatRole.Assistant &&
                !run.BaselineMessageIds.Contains(message.Id))
            .LastOrDefault()?.Content;
        CompleteManagedRun(run, session, ManagedChatRunStatus.Completed, final, null);
    }

    private void CompleteManagedRun(
        ManagedChatRun run,
        ManagedChatSession? session,
        ManagedChatRunStatus status,
        string? result,
        string? error)
    {
        if (session is not null)
        {
            lock (session.Gate)
            {
                if (run.CancelRequested && status == ManagedChatRunStatus.Completed)
                {
                    status = ManagedChatRunStatus.Canceled;
                    result = null;
                }
                if (!run.Complete(status, result, error))
                    return;
                if (ReferenceEquals(session.ActiveRun, run))
                    session.ActiveRun = null;
            }
        }
        else if (!run.Complete(status, result, error))
            return;

        SignalRunStateChanged();
        lock (managedRunsGate)
        {
            terminalManagedRuns.Enqueue(run.RunId);
            while (terminalManagedRuns.Count > MaximumRetainedRuns)
            {
                var old = terminalManagedRuns.Dequeue();
                if (managedRuns.TryGetValue(old, out var candidate) &&
                    ManagedChatRun.IsTerminal(candidate.Snapshot().Status))
                    managedRuns.Remove(old);
            }
        }
    }

    private void AddWaitEdge(Guid callerChatId, Guid targetChatId)
    {
        lock (managedRunsGate)
        {
            if (WouldCreateCycleLocked(callerChatId, targetChatId))
                throw new ChatManagementException(
                    "WaitCycle",
                    "Waiting would create a cyclic dependency between chats.");

            if (!waitEdges.TryGetValue(callerChatId, out var targets))
                waitEdges[callerChatId] = targets = [];
            targets[targetChatId] = targets.GetValueOrDefault(targetChatId) + 1;
        }
    }

    private void RemoveWaitEdge(Guid callerChatId, Guid targetChatId)
    {
        lock (managedRunsGate)
        {
            if (!waitEdges.TryGetValue(callerChatId, out var targets) ||
                !targets.TryGetValue(targetChatId, out var count))
                return;
            if (count <= 1)
                targets.Remove(targetChatId);
            else
                targets[targetChatId] = count - 1;
            if (targets.Count == 0)
                waitEdges.Remove(callerChatId);
        }
    }

    private bool WouldCreateCycleLocked(Guid callerChatId, Guid targetChatId)
    {
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(targetChatId);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current == callerChatId)
                return true;
            if (!visited.Add(current) || !waitEdges.TryGetValue(current, out var next))
                continue;
            foreach (var target in next.Keys)
                pending.Push(target);
        }

        return false;
    }

    private static void EnsureNotSelf(Guid callerChatId, Guid targetChatId, string operation)
    {
        if (callerChatId == targetChatId)
            throw new ChatManagementException(
                "SelfOperation",
                $"A chat cannot {operation} its own run through Chat Management.");
    }

    private static string Truncate(string value) =>
        value.Length <= MaximumReturnedMessageCharacters
            ? value
            : value[..MaximumReturnedMessageCharacters] + "…";
}
