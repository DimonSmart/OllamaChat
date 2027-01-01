using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Services;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using Microsoft.Extensions.Hosting;

namespace ChatClient.Api.Services.ToDot;

/// <summary>Host-side delivery, never spends LLM tokens polling. The existing ChatManager decides admission and executes each turn.</summary>
internal sealed class ToDotTaskDispatcher(ChatManager chats, IServiceScopeFactory scopes, ILogger<ToDotTaskDispatcher> logger) : BackgroundService
{
    internal SemaphoreSlim RouteGate { get; } = new(1, 1);
    private readonly HashSet<Guid> liveRuns = [];
    private readonly HashSet<Guid> liveDeliveries = [];
    private readonly HashSet<string> reportedInvalidRecords = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var changed = chats.NextStateChange();
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<IUserSettingsService>();
                var saved = scope.ServiceProvider.GetRequiredService<ISavedChatService>();
                var catalog = scope.ServiceProvider.GetRequiredService<IAgentDefinitionCatalog>();
                var root = Path.GetFullPath((await settings.GetSettingsAsync(stoppingToken)).SavedChats.StorageRoot);
                var roots = chats.GetSessions().Where(c => c.Runtime.IsToDotRoot)
                    .Select(c => c.Runtime.SavedStorageRoot).OfType<string>().Append(root)
                    .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                foreach (var storage in roots)
                    foreach (var task in await ToDotTaskStore.ReadAsync(storage, stoppingToken, includeDelivered: false, onInvalidRecord: ReportInvalidRecord))
                    {
                        if (task.State is ToDotTaskState.Delivered or ToDotTaskState.DeliveryFailed)
                            continue;
                        try
                        { await AdvanceAsync(storage, task, saved, settings, catalog, stoppingToken); }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                        catch (Exception ex) { logger.LogWarning(ex, "ToDot task {TaskId} could not advance.", task.Id); }
                    }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "Could not read ToDot tasks."); }
            // Run completions and chat admission changes wake the dispatcher. A bounded fallback
            // also picks up new durable requests and handles a missed notification after restart.
            await Task.WhenAny(changed, Task.Delay(TimeSpan.FromSeconds(1), stoppingToken));
        }
    }

    private void ReportInvalidRecord(string path, Exception ex)
    {
        if (reportedInvalidRecords.Add(path))
            logger.LogWarning("Skipping invalid ToDot task record {Path}: {ErrorType}", path, ex.GetType().Name);
    }

    private async Task<ManagedChatSession?> OpenAsync(string root, Guid id, ISavedChatService saved, CancellationToken token)
    {
        var document = await saved.GetAsync(root, id, token);
        if (document is null)
            return null;
        if (chats.GetSession(id) is { } current)
            return ChatSessionRuntimeBuilder.HaveEquivalentWorkspacePaths(root, current.Runtime.SavedStorageRoot) ? current : null;
        return await chats.RestoreAsync(document, token);
    }

    internal async Task AdvanceAsync(string root, ToDotTask task, ISavedChatService saved,
        IUserSettingsService settings, IAgentDefinitionCatalog catalog, CancellationToken token)
    {

        await RouteGate.WaitAsync(token);
        try
        {
            // Cancellation and dispatch share the gate, including the queued -> running transition.
            // A scan may have been taken before another turn canceled the task.
            var current = await ToDotTaskStore.FindAsync(root, task.Id, token, includeDelivered: false);
            if (current is not null)
                await AdvanceCoreAsync(root, current, saved, settings, catalog, token);
        }
        finally { RouteGate.Release(); }
    }

    internal async Task<string> CancelTaskAsync(string root, Guid owner, Guid taskId, CancellationToken token)
    {
        Guid runId;
        await RouteGate.WaitAsync(token);
        try
        {
            var task = await ToDotTaskStore.FindAsync(root, taskId, token);
            if (task is null || task.ToDotChatId != owner)
                throw new ChatManagementException("TaskNotFound", "Choose a task belonging to this ToDot from list_todot_tasks.");
            if (task.Canceled)
                return "Canceled";
            if (task.State == ToDotTaskState.Queued)
            {
                await ToDotTaskStore.SaveAsync(root, CanceledTask(task, beforeStart: true), token);
                return "Canceled";
            }
            if (task.State != ToDotTaskState.Running)
                return "AlreadyFinished";
            if (task.RunId is not Guid activeRun || !liveRuns.Contains(task.Id) ||
                chats.GetManagedRunSnapshot(activeRun) is not { } current || current.ChatId != task.TopicChatId)
                throw new ChatManagementException("TaskNotRunning", "The active run is unavailable; inspect the topic. No other run was canceled.");
            runId = activeRun;
        }
        finally { RouteGate.Release(); }

        // Do not block unrelated routing or dispatcher work on the cancellation wait.
        // ChatManager validates the exact run is still active, so a newer turn in the
        // same topic cannot accidentally be stopped in the race with completion.
        var run = await chats.CancelManagedRunAsync(owner, runId);
        if (run.Status != ManagedChatRunStatus.Canceled)
            return ManagedChatRun.IsTerminal(run.Status) ? "AlreadyFinished" : "NotCanceled";

        await RouteGate.WaitAsync(token);
        try
        {
            var task = await ToDotTaskStore.FindAsync(root, taskId, token);
            if (task is { State: ToDotTaskState.Running } && task.ToDotChatId == owner && task.RunId == runId)
            {
                await ToDotTaskStore.SaveAsync(root, CanceledTask(task, beforeStart: false), token);
                liveRuns.Remove(taskId);
            }
            // The dispatcher may already have saved the same canceled outcome.
            return "Canceled";
        }
        finally { RouteGate.Release(); }
    }

    private static ToDotTask CanceledTask(ToDotTask task, bool beforeStart) => task with
    {
        State = ToDotTaskState.Ready,
        Canceled = true,
        Result = beforeStart ? "Task canceled before it started." :
            "Task canceled. Existing files and completed external effects are not undone.",
        Error = null
    };

    private async Task AdvanceCoreAsync(string root, ToDotTask task, ISavedChatService saved,
        IUserSettingsService settings, IAgentDefinitionCatalog catalog, CancellationToken token)
    {
        // A queue can retain work while autosave is paused, but cannot start new turns
        // that have no durable checkpoint. Already running work is not replayed.
        var configuration = await settings.GetSettingsAsync(token);
        if (!configuration.SavedChats.AutoSaveEnabled && task.State is (ToDotTaskState.Queued or ToDotTaskState.Ready))
            return;
        Task Save(ToDotTask value) => ToDotTaskStore.SaveAsync(root, value, token);
        switch (task.State)
        {
            case ToDotTaskState.Queued:
                {
                    var document = await saved.GetAsync(root, task.TopicChatId, token);
                    if (document is null)
                    {
                        await Save(task with { State = ToDotTaskState.Ready, Error = "Topic was removed." });
                        return;
                    }
                    try
                    {
                        var owner = await saved.GetAsync(root, task.ToDotChatId, token);
                        if (owner is null)
                            throw new ChatManagementException("ToDotRequired", "The parent ToDot was removed.");
                        var policy = owner.Launch.Overrides.ToDotExecution ?? ToDotExecutionSettings.FromDefaults(configuration);
                        await ToDotRoutingPolicy.ValidateSavedTopicAsync(policy, catalog, document, task.ToDotChatId, null, token);
                        if (chats.GetSession(task.TopicChatId)?.Runtime.HasSharedAutoApproval == true &&
                            !configuration.ToDotRouting.SharedSandboxAutoApprove)
                            throw new ChatManagementException("TopicLaunchPolicyChanged", "Close and reopen the topic to apply changed shell approval settings.");
                    }
                    catch (ChatManagementException ex)
                    {
                        await Save(task with { State = ToDotTaskState.Ready, Error = ex.Message });
                        return;
                    }
                    var parent = await OpenAsync(root, task.ToDotChatId, saved, token);
                    var topic = await OpenAsync(root, task.TopicChatId, saved, token);
                    if (parent is null || !parent.Runtime.IsToDotRoot || topic is null || topic.ParentChatId != task.ToDotChatId || !topic.Runtime.IsToDotTopic)
                    {
                        await Save(task with { State = ToDotTaskState.Ready, Error = "Topic or ToDot was removed." });
                        return;
                    }
                    if (topic.IsBusy || topic.Elicitation.Pending.Count != 0)
                        return;
                    // Write intent before starting side effects. An uncertain launch after a crash is not retried.
                    await Save(task with { State = ToDotTaskState.Running });
                    try
                    {
                        var started = chats.StartToDotRequest(task.ToDotChatId, task.TopicChatId, RequestMessage(task), task.RecallMemory);
                        if (started.Status == ChatRunStartStatus.Busy)
                            await Save(task);
                        else if (started.RunId is Guid id)
                        {
                            liveRuns.Add(task.Id);
                            await Save(task with { State = ToDotTaskState.Running, RunId = id });
                        }
                        else
                            await Save(task with { State = ToDotTaskState.Ready, Error = "Topic is unavailable." });
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "ToDot task {TaskId} could not start.", task.Id);
                        await Save(task with { State = ToDotTaskState.Ready, Error = "Task could not start; inspect its topic." });
                    }
                    break;
                }
            case ToDotTaskState.Running:
                {
                    if (task.RunId is not Guid id || !liveRuns.Contains(task.Id) || chats.GetManagedRunSnapshot(id) is not { } run)
                    {
                        liveRuns.Remove(task.Id);
                        // A stable saved child turn can recover a completed result after a process restart.
                        var doc = await saved.GetAsync(root, task.TopicChatId, token);
                        var answer = FindRecordedAnswer(doc, RequestMessage(task));
                        await Save(task with
                        {
                            State = ToDotTaskState.Ready,
                            Result = answer,
                            Error = answer is null ? "Task was interrupted; its external effects were not replayed. Inspect the topic." : null
                        });
                        return;
                    }
                    if (!ManagedChatRun.IsTerminal(run.Status))
                        return;
                    if (run.Status == ManagedChatRunStatus.Canceled)
                    {
                        await Save(CanceledTask(task, beforeStart: false));
                        liveRuns.Remove(task.Id);
                        return;
                    }
                    await Save(task with
                    {
                        State = ToDotTaskState.Ready,
                        Result = run.Status == ManagedChatRunStatus.Completed ? run.Result : null,
                        Error = run.Status == ManagedChatRunStatus.Completed && !string.IsNullOrWhiteSpace(run.Result)
                            ? null : run.Error ?? $"Task ended with {run.Status} and no answer."
                    });
                    liveRuns.Remove(task.Id);
                    break;
                }
            case ToDotTaskState.Ready:
                {
                    var parent = await OpenAsync(root, task.ToDotChatId, saved, token);
                    if (parent is null || !parent.Runtime.IsToDotRoot)
                    {
                        await Save(task with { State = ToDotTaskState.DeliveryFailed });
                        return;
                    }
                    if (parent.IsBusy || parent.Elicitation.Pending.Count != 0)
                        return;
                    // The result turn is admitted through the same gate as ordinary input.
                    var message = ResultMessage(task);
                    await Save(task with { State = ToDotTaskState.Delivering });
                    var started = chats.TryStartToDotResult(task.ToDotChatId, task.TopicChatId, task.Topic, message);
                    if (started is null)
                    { await Save(task); return; }
                    liveDeliveries.Add(task.Id);
                    await Save(task with { State = ToDotTaskState.Delivering, DeliveryRunId = started.Value });
                    break;
                }
            case ToDotTaskState.Delivering:
                {
                    if (!liveDeliveries.Contains(task.Id) || task.DeliveryRunId is not Guid id || chats.GetManagedRunSnapshot(id) is not { } delivery)
                    {
                        liveDeliveries.Remove(task.Id);
                        // A completed stable checkpoint proves the event was consumed. Otherwise retain the result for manual inspection.
                        var doc = await saved.GetAsync(root, task.ToDotChatId, token);
                        var consumed = FindRecordedAnswer(doc, ResultMessage(task)) is not null;
                        await Save(task with { State = consumed ? ToDotTaskState.Delivered : ToDotTaskState.DeliveryFailed });
                        return;
                    }
                    if (!ManagedChatRun.IsTerminal(delivery.Status))
                        return;
                    var completed = delivery.Status == ManagedChatRunStatus.Completed &&
                        FindRecordedAnswer(await saved.GetAsync(root, task.ToDotChatId, token), ResultMessage(task)) is not null;
                    await Save(task with { State = completed ? ToDotTaskState.Delivered : ToDotTaskState.DeliveryFailed });
                    liveDeliveries.Remove(task.Id);
                    break;
                }
        }
    }

    internal static ToDotDeliveryMessage RequestMessage(ToDotTask task) =>
        new(new ToDotDeliveryMetadata(task.Id, ToDotDeliveryKind.Request, task.Topic,
            OriginalUserMessage: task.OriginalUserMessage, EnvelopeVersion: ToDotDeliveryMetadata.CurrentEnvelopeVersion), task.Request);

    internal static string? FindRecordedAnswer(SavedChatDocument? document, ToDotDeliveryMessage input)
    {
        if (document is null)
            return null;
        var start = document.Messages.FindIndex(m => m.Role == AppChatRole.User && !m.IsCanceled &&
            m.AgentId?.StartsWith("chat:", StringComparison.OrdinalIgnoreCase) == true &&
            (m.ToDotDelivery is { } delivery
                ? delivery.TaskId == input.Metadata.TaskId && delivery.Kind == input.Metadata.Kind
                : m.Content == input.ModelText || m.Content == input.LegacyModelText));
        if (start < 0)
            return null;
        return document.Messages.Skip(start + 1).TakeWhile(m => m.Role != AppChatRole.User)
            .LastOrDefault(m => m.Role == AppChatRole.Assistant && !m.IsCanceled && !string.IsNullOrWhiteSpace(m.Content) && !m.Content.StartsWith("Agent runtime error:", StringComparison.Ordinal))?.Content;
    }

    internal static ToDotDeliveryMessage ResultMessage(ToDotTask task) =>
        new(new ToDotDeliveryMetadata(task.Id, task.Error is null ? ToDotDeliveryKind.Result : ToDotDeliveryKind.Failed,
            task.Topic, task.Request, string.IsNullOrWhiteSpace(task.OriginalUserMessage) ? null : BoundedResult(task.OriginalUserMessage),
            EnvelopeVersion: ToDotDeliveryMetadata.CurrentEnvelopeVersion),
            task.Error ?? BoundedResult(task.Result));

    private static string BoundedResult(string? result) => result is { Length: > 12000 }
        ? result[..12000] + "\n[Result truncated for ToDot context; the full answer is in the topic chat.]"
        : result ?? "";
}
