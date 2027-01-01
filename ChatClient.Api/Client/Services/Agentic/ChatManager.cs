using ChatClient.Api.Services.ToDot;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Api.Services;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ChatClient.Api.Client.Services.Agentic;

public enum ChatSendResult { Completed, Busy, NotFound }
public enum OpenChatStatus { Idle, Running, WaitingForUser, Error, Closing, WaitingForDependency }

public sealed class ChatDraft
{
    public string? Text { get; set; }
    public List<AppChatMessageFile> Files { get; } = [];
}

public sealed class ManagedChatSession
{
    internal ManagedChatSession(AsyncServiceScope scope)
    {
        Scope = scope;
        Runtime = scope.ServiceProvider.GetRequiredService<UnifiedAgentRuntimeChatSessionService>();
        View = new AgenticChatViewModelService(Runtime);
        Elicitation = scope.ServiceProvider.GetRequiredService<ChatElicitationMailbox>();
        Trace = scope.ServiceProvider.GetRequiredService<HarnessTraceSession>();
        Capture = scope.ServiceProvider.GetRequiredService<ContextCaptureStore>();
    }

    internal AsyncServiceScope Scope { get; }
    internal CancellationTokenSource Lifetime { get; } = new();
    internal object Gate { get; } = new();
    internal Task? Operation { get; set; }
    internal ManagedChatRun? ActiveRun { get; set; }
    internal CancellationTokenSource? OperationCancellation { get; set; }
    internal Task? OperationCancellationSignal { get; set; }
    internal Task? Cancellation { get; set; }
    internal Task? Closing { get; set; }
    // A request can be admitted or interrupted before its next successful saved checkpoint.
    internal DateTime? LastActivityAtUtc { get; set; }
    public Guid Id => Runtime.Id;
    public DateTime CreatedAtUtc { get; internal set; } = DateTime.UtcNow;
    public Guid? ParentChatId { get; internal set; }
    public ChatDraft Draft { get; } = new();
    private string? generatedTitle;
    public string? SavedTitle { get; internal set; }
    public string Title
    {
        get
        {
            if (SavedTitle is { Length: > 0 } savedTitle)
                return savedTitle;
            if (generatedTitle is not null)
                return generatedTitle;
            if (View.Messages.FirstOrDefault(message => message.Role == AppChatRole.User) is { } first)
                return generatedTitle = new FirstMessageChatTitleGenerator().Generate(first.RawContent);
            return Runtime.Agents.FirstOrDefault()?.AgentName ?? "New chat";
        }
    }
    internal int DependencyWaits;
    public OpenChatStatus Status => IsClosing ? OpenChatStatus.Closing :
        Runtime.RequiresReset ? OpenChatStatus.Error :
        Runtime.PendingToolApproval is not null || Elicitation.Pending.Count != 0 ? OpenChatStatus.WaitingForUser :
        Volatile.Read(ref DependencyWaits) > 0 ? OpenChatStatus.WaitingForDependency :
        IsBusy ? OpenChatStatus.Running : OpenChatStatus.Idle;
    public bool CanStop
    {
        get
        {
            lock (Gate)
                return Closing is null && (ActiveRun is not null || IsBusy || Elicitation.Pending.Count != 0);
        }
    }
    public bool RequiresCloseConfirmation => IsBusy || Elicitation.Pending.Count != 0;
    public bool IsClosing { get { lock (Gate) return Closing is not null; } }
    public UnifiedAgentRuntimeChatSessionService Runtime { get; }
    public AgenticChatViewModelService View { get; }
    public ChatElicitationMailbox Elicitation { get; }
    public HarnessTraceSession Trace { get; }
    public ContextCaptureStore Capture { get; }
    public bool IsBusy
    {
        get { lock (Gate) return Operation is { IsCompleted: false } || Runtime.IsAnswering || Runtime.PendingToolApproval is not null; }
    }
}

public sealed partial class ChatManager(IServiceScopeFactory scopeFactory, ILogger<ChatManager> logger) : IHostedService, IAsyncDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, ManagedChatSession> sessions = [];
    private readonly Dictionary<Guid, Task<ManagedChatSession>> initializing = [];
    private readonly CancellationTokenSource shutdownLifetime = new();
    private bool stopping;
    private Task? shutdown;

    public event Action<ManagedChatSession>? SessionClosed;

    public IReadOnlyList<ManagedChatSession> GetSessions()
    {
        lock (gate)
            return sessions.Values.ToArray();
    }

    public ManagedChatSession? GetSession(Guid id)
    {
        lock (gate)
            return sessions.GetValueOrDefault(id);
    }

    internal bool IsIdleForDreaming(Guid id, DateTime cutoffUtc)
    {
        lock (gate)
        {
            if (stopping || initializing.ContainsKey(id))
                return false;
            if (!sessions.TryGetValue(id, out var session))
                return true;
            lock (session.Gate)
                return session.Status == OpenChatStatus.Idle && session.ActiveRun is null &&
                    session.Cancellation is not { IsCompleted: false } &&
                    (session.LastActivityAtUtc is not { } activity || activity <= cutoffUtc);
        }
    }

    public void UpdateSavedTitle(Guid id, string title)
    {
        if (GetSession(id) is { } session)
            session.SavedTitle = string.IsNullOrWhiteSpace(title) ? "New chat" : title.Trim();
    }

    public async Task RenameAsync(Guid id, string title)
    {
        var session = GetSession(id) ?? throw new InvalidOperationException("The chat is no longer open.");
        if (session.IsClosing || session.CanStop)
            throw new InvalidOperationException("Stop the chat before renaming it.");
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Enter a chat name.", nameof(title));

        var normalized = title.Trim();
        await session.Runtime.RenameSavedChatAsync(normalized);

        session.Runtime.InitialTitle = normalized;
        UpdateSavedTitle(id, normalized);
    }

    public Task<ManagedChatSession> CreateAsync(ChatEngineSessionStartRequest request,
        CancellationToken cancellationToken = default, IProgress<ChatSessionStartProgress>? progress = null,
        string? title = null, Guid? parentChatId = null)
        => OpenAsync(Guid.NewGuid(), async (session, token) =>
        {
            session.ParentChatId = parentChatId;
            session.Runtime.ParentChatId = parentChatId;
            session.SavedTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
            session.Runtime.InitialTitle = session.SavedTitle;
            var launch = request;
            if (request.RuntimeReference?.Kind == AgentDefinitionKind.SavedAgent &&
                ToDotAgentDefinitions.IsToDot(request.RuntimeReference.Id))
            {
                var execution = request.Overrides.ToDotExecution;
                if (execution is null)
                {
                    var settings = session.Scope.ServiceProvider.GetService<IUserSettingsService>();
                    if (settings is not null)
                        execution = ToDotExecutionSettings.FromDefaults(await settings.GetSettingsAsync(token));
                }
                if (execution is not null)
                {
                    execution = execution.Snapshot();
                    var basePath = ToDotRoutingPolicy.WorkspacesRoot(execution.WorkspacesRoot, create: true);
                    execution = execution with { WorkspacesRoot = basePath };
                    var ownRoot = ToDotRoutingPolicy.SharedWorkspaceRoot(basePath, session.Id, create: true);
                    launch = request.Snapshot(request.Overrides with { ToDotExecution = execution, WorkspacePath = ownRoot });
                }
            }
            await session.Runtime.StartAsync(launch, token, progress);
            if (session.Runtime.IsToDotRoot || session.Runtime.IsToDotTopic)
            {
                if (session.Runtime.IsToDotRoot && session.SavedTitle is null)
                    session.Runtime.InitialTitle = session.SavedTitle = "ToDot";
                await session.Runtime.SaveToDotCheckpointAsync();
                if (session.Runtime.SavedStorageRoot is null)
                    throw new InvalidOperationException("ToDot requires enabled, writable saved chats.");
            }
        }, cancellationToken);

    public Task<ManagedChatSession> RestoreAsync(SavedChatDocument chat,
        CancellationToken cancellationToken = default, IProgress<ChatSessionRestoreProgress>? progress = null)
        => OpenAsync(chat.Id, async (session, token) =>
        {
            session.CreatedAtUtc = chat.CreatedAtUtc;
            session.ParentChatId = chat.ParentChatId;
            session.Runtime.ParentChatId = chat.ParentChatId;
            await session.Runtime.RestoreSavedChatAsync(chat, token, progress);
            session.SavedTitle = chat.Title;
        }, cancellationToken);

    private Task<ManagedChatSession> OpenAsync(Guid id, Func<ManagedChatSession, CancellationToken, Task> initialize,
        CancellationToken cancellationToken)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(stopping, this);
            if (sessions.TryGetValue(id, out var existing))
            {
                lock (existing.Gate)
                    return existing.Closing is { } closing
                        ? ReopenAfterCloseAsync(closing, id, initialize, cancellationToken)
                        : Task.FromResult(existing);
            }
            if (initializing.TryGetValue(id, out var pending))
                return pending;
            if (sessions.Count + initializing.Count >= MaximumOpenChats)
                throw new ChatManagementException("ChatLimit", $"No more than {MaximumOpenChats} chats can be open at once.");
            var task = Task.Run(() => InitializeAsync(id, initialize, cancellationToken));
            initializing.Add(id, task);
            return task;
        }
    }

    private async Task<ManagedChatSession> ReopenAfterCloseAsync(Task closing, Guid id,
        Func<ManagedChatSession, CancellationToken, Task> initialize, CancellationToken cancellationToken)
    {
        await closing.WaitAsync(cancellationToken).ConfigureAwait(false);
        return await OpenAsync(id, initialize, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ManagedChatSession> InitializeAsync(Guid id,
        Func<ManagedChatSession, CancellationToken, Task> initialize, CancellationToken cancellationToken)
    {
        var scope = scopeFactory.CreateAsyncScope();
        ManagedChatSession? session = null;
        try
        {
            scope.ServiceProvider.GetRequiredService<ChatSessionIdentity>().Id = id;
            session = new ManagedChatSession(scope);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdownLifetime.Token);
            await initialize(session, linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(stopping, this);
                sessions.Add(id, session);
                session.Elicitation.Changed += SignalRunStateChanged;
                session.Runtime.SessionStateChanged += SignalRunStateChanged;
            }
            return session;
        }
        catch
        {
            try
            {
                if (session is not null)
                {
                    try
                    {
                        await session.View.DisposeAsync();
                    }
                    finally
                    {
                        session.Lifetime.Dispose();
                    }
                }
            }
            finally { await scope.DisposeAsync(); }
            throw;
        }
        finally
        {
            lock (gate)
                initializing.Remove(id);
        }
    }

    public async Task<ChatSendResult> SendAsync(Guid id, string text, IReadOnlyList<AppChatMessageFile>? files = null,
        CancellationToken cancellationToken = default)
    {
        var session = GetSession(id);
        if (session is null)
            return ChatSendResult.NotFound;
        try
        {
            await RunAsync(session, token => session.Runtime.SendAsync(text, files, token), cancellationToken);
            return ChatSendResult.Completed;
        }
        catch (ChatSessionBusyException) { return ChatSendResult.Busy; }
        catch (ObjectDisposedException) when (session.Closing is not null) { return ChatSendResult.NotFound; }
    }

    // The dispatcher acquires the same admission gate as human sends. No model call occurs under the lock.
    internal Task? TryStartTimerTurn(Guid id, Guid timerId, string text, CancellationToken cancellationToken)
    {
        var session = GetSession(id) ?? throw new InvalidOperationException("Chat is not open.");
        if (!session.Runtime.IsDirectSavedAgent || session.Runtime.RequiresReset)
            throw new InvalidOperationException("Chat cannot continue autonomously.");
        lock (session.Gate)
        {
            if (session.IsBusy || session.Elicitation.Pending.Count != 0)
                return null;
            try
            {
                return StartOperationLocked(session,
                    token => session.Runtime.SendFromTimerAsync(timerId, text, token), cancellationToken);
            }
            catch (ChatSessionBusyException) { return null; }
        }
    }

    public Task RunOnStartAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var session = GetSession(id) ?? throw new KeyNotFoundException("Chat session not found.");
        return RunAsync(session, session.Runtime.RunOnStartAsync, cancellationToken);
    }

    // Approval may resume an idle native run, or unblock an already executing tool call.
    public Task RespondToToolApprovalAsync(Guid id, ToolApprovalDecision decision)
    {
        var session = GetSession(id) ?? throw new KeyNotFoundException("Chat session not found.");
        lock (session.Gate)
        {
            ObjectDisposedException.ThrowIf(session.Closing is not null, session);
            if (session.Operation is { IsCompleted: false })
            {
                session.ActiveRun?.MarkRunning();
                return session.Runtime.RespondToToolApprovalAsync(decision, session.Lifetime.Token);
            }

            var managedRun = session.ActiveRun;
            var operation = RunAsync(
                session,
                token => session.Runtime.RespondToToolApprovalAsync(decision, token),
                default,
                allowApproval: true,
                allowManagedRun: managedRun is not null);
            if (managedRun is not null)
            {
                managedRun.MarkRunning();
                _ = ObserveRunOperationAsync(managedRun, session, operation);
            }
            return operation;
        }
    }

    private static Task RunAsync(ManagedChatSession session, Func<CancellationToken, Task> run,
        CancellationToken cancellationToken, bool allowApproval = false, bool allowManagedRun = false)
    {
        lock (session.Gate)
            return StartOperationLocked(session, run, cancellationToken, allowApproval, allowManagedRun);
    }

    private static Task StartOperationLocked(
        ManagedChatSession session,
        Func<CancellationToken, Task> run,
        CancellationToken cancellationToken,
        bool allowApproval = false,
        bool allowManagedRun = false)
    {
        ObjectDisposedException.ThrowIf(session.Closing is not null, session);
        if (session.Operation is { IsCompleted: false } || session.Cancellation is { IsCompleted: false } ||
            (!allowApproval && session.Runtime.PendingToolApproval is not null) ||
            (!allowManagedRun && session.ActiveRun is not null))
            throw new ChatSessionBusyException();
        var linked = CancellationTokenSource.CreateLinkedTokenSource(session.Lifetime.Token, cancellationToken);
        session.OperationCancellation = linked;
        session.LastActivityAtUtc = DateTime.UtcNow;
        session.Operation = Task.Run(async () =>
        {
            try
            {
                await run(linked.Token).ConfigureAwait(false);
            }
            finally
            {
                Task? signal;
                lock (session.Gate)
                {
                    session.OperationCancellation = null;
                    session.LastActivityAtUtc = DateTime.UtcNow;
                    signal = session.OperationCancellationSignal;
                    session.OperationCancellationSignal = null;
                }
                try
                {
                    if (signal is not null)
                        await signal.ConfigureAwait(false);
                }
                finally
                {
                    linked.Dispose();
                }
            }
        });
        return session.Operation;
    }

    public Task CancelAsync(Guid id)
    {
        if (GetSession(id) is not { } session)
            return Task.CompletedTask;
        lock (session.Gate)
            return CancelSessionLocked(session);
    }

    // The caller holds session.Gate, including when targeting a specific managed run.
    private Task CancelSessionLocked(ManagedChatSession session)
    {
        if (session.Closing is not null)
            return session.Closing;
        if (session.Cancellation is { IsCompleted: false })
            return session.Cancellation;
        var managedRun = session.ActiveRun;
        managedRun?.RequestCancellation();
        session.Elicitation.CancelPending();
        var signal = session.OperationCancellationSignal =
            session.OperationCancellation?.CancelAsync() ?? Task.CompletedTask;
        var operation = session.Operation;
        return session.Cancellation = Task.Run(async () =>
        {
            try
            {
                await signal.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Chat cancellation callback failed.");
            }
            await session.Runtime.CancelAsync().ConfigureAwait(false);
            if (operation is not null)
                try
                {
                    await operation.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            if (managedRun is not null)
                CompleteManagedRun(managedRun, session, ManagedChatRunStatus.Canceled, null, null);
        });
    }

    public Task CloseAsync(Guid id)
    {
        lock (gate)
        {
            if (!sessions.TryGetValue(id, out var session))
                return Task.CompletedTask;
            lock (session.Gate)
                return session.Closing ??= Task.Run(() => CloseCoreAsync(session));
        }
    }

    private async Task CloseCoreAsync(ManagedChatSession session)
    {
        ManagedChatRun? managedRun;
        lock (session.Gate)
        {
            managedRun = session.ActiveRun;
            managedRun?.RequestCancellation();
        }

        try
        {
            session.Elicitation.Dispose();
            session.Elicitation.Changed -= SignalRunStateChanged;
            session.Runtime.SessionStateChanged -= SignalRunStateChanged;
            SignalRunStateChanged();
            try
            {
                await session.Lifetime.CancelAsync();
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Chat lifetime cancellation callback failed.");
            }
            if (session.Cancellation is { } cancellation)
                try
                {
                    await cancellation;
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Chat cancellation ended during close.");
                }
            try
            {
                await session.Runtime.CancelAsync();
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Chat runtime cancellation ended during close.");
            }
            if (session.Operation is { } operation)
                try
                {
                    await operation;
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Chat operation ended during close.");
                }
            if (managedRun is not null)
                CompleteManagedRun(managedRun, session, ManagedChatRunStatus.Canceled, null, null);
        }
        finally
        {
            try
            {
                try
                {
                    await session.View.DisposeAsync();
                }
                finally
                {
                    await session.Scope.DisposeAsync();
                }
            }
            finally
            {
                session.Lifetime.Dispose();
                lock (gate)
                    sessions.Remove(session.Id);
                if (SessionClosed is { } handlers)
                    foreach (Action<ManagedChatSession> handler in handlers.GetInvocationList())
                        try
                        {
                            handler(session);
                        }
                        catch (Exception ex)
                        {
                            logger.LogDebug(ex, "Chat close observer failed.");
                        }
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            stopping = true;
            return shutdown ??= Task.Run(ShutdownAsync);
        }
    }

    private async Task ShutdownAsync()
    {
        Task<ManagedChatSession>[] pending;
        Guid[] ids;
        lock (gate)
        {
            pending = initializing.Values.ToArray();
            ids = sessions.Keys.ToArray();
        }
        await shutdownLifetime.CancelAsync();
        await Task.WhenAll(ids.Select(async id =>
        {
            try
            {
                await CloseAsync(id);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not close chat {ChatId}.", id);
            }
        }).Concat(pending.Select(async task =>
        {
            try
            {
                await task;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Chat initialization ended during shutdown.");
            }
        })));
    }

    public async ValueTask DisposeAsync() => await StopAsync(default);
}
