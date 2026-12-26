using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using Microsoft.Extensions.Hosting;

namespace ChatClient.Api.Services.Dot;

/// <summary>Host-side delivery, never spends LLM tokens polling. The existing ChatManager decides admission and executes each turn.</summary>
internal sealed class DotTaskDispatcher(ChatManager chats, IServiceScopeFactory scopes, ILogger<DotTaskDispatcher> logger) : BackgroundService
{
    internal SemaphoreSlim RouteGate { get; } = new(1, 1);
    private readonly HashSet<Guid> liveRuns = [];
    private readonly HashSet<Guid> liveDeliveries = [];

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
                var root = Path.GetFullPath((await settings.GetSettingsAsync(stoppingToken)).SavedChats.StorageRoot);
                var roots = chats.GetSessions().Where(c => c.Runtime.IsDotRoot)
                    .Select(c => c.Runtime.SavedStorageRoot).OfType<string>().Append(root)
                    .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                foreach (var storage in roots)
                foreach (var task in await DotTaskStore.ReadAsync(storage, stoppingToken, includeDelivered: false))
                {
                    if (task.State is DotTaskState.Delivered or DotTaskState.DeliveryFailed) continue;
                    try { await AdvanceAsync(storage, task, saved, stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception ex) { logger.LogWarning(ex, "Dot task {TaskId} could not advance.", task.Id); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "Could not read Dot tasks."); }
            // Run completions and chat admission changes wake the dispatcher. A bounded fallback
            // also picks up new durable requests and handles a missed notification after restart.
            await Task.WhenAny(changed, Task.Delay(TimeSpan.FromSeconds(1), stoppingToken));
        }
    }

    private async Task<ManagedChatSession?> OpenAsync(string root, Guid id, ISavedChatService saved, CancellationToken token)
    {
        if (chats.GetSession(id) is { } current)
            return ChatSessionRuntimeBuilder.HaveEquivalentWorkspacePaths(root, current.Runtime.SavedStorageRoot) ? current : null;
        var document = await saved.GetAsync(root, id, token);
        return document is null ? null : await chats.RestoreAsync(document, token);
    }

    internal async Task AdvanceAsync(string root, DotTask task, ISavedChatService saved, CancellationToken token)
    {
        Task Save(DotTask value) => DotTaskStore.SaveAsync(root, value, token);
        switch (task.State)
        {
            case DotTaskState.Queued:
            {
                var parent = await OpenAsync(root, task.DotChatId, saved, token);
                var topic = await OpenAsync(root, task.TopicChatId, saved, token);
                if (parent is null || !parent.Runtime.IsDotRoot || topic is null || topic.ParentChatId != task.DotChatId)
                {
                    await Save(task with { State = DotTaskState.Ready, Error = "Topic or Dot was removed." });
                    return;
                }
                if (topic.IsBusy || topic.Elicitation.Pending.Count != 0) return;
                // Write intent before starting side effects. An uncertain launch after a crash is not retried.
                await Save(task with { State = DotTaskState.Running });
                try
                {
                    var started = chats.StartDotRequest(task.DotChatId, task.TopicChatId, RequestMessage(task), task.RecallMemory);
                    if (started.Status == ChatRunStartStatus.Busy)
                        await Save(task);
                    else if (started.RunId is Guid id)
                    {
                        liveRuns.Add(task.Id);
                        await Save(task with { State = DotTaskState.Running, RunId = id });
                    }
                    else await Save(task with { State = DotTaskState.Ready, Error = "Topic is unavailable." });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Dot task {TaskId} could not start.", task.Id);
                    await Save(task with { State = DotTaskState.Ready, Error = "Task could not start; inspect its topic." });
                }
                break;
            }
            case DotTaskState.Running:
            {
                if (task.RunId is not Guid id || !liveRuns.Contains(task.Id) || chats.GetManagedRunSnapshot(id) is not { } run)
                {
                    liveRuns.Remove(task.Id);
                    // A stable saved child turn can recover a completed result after a process restart.
                    var doc = await saved.GetAsync(root, task.TopicChatId, token);
                    var answer = FindRecordedAnswer(doc, RequestMessage(task));
                    await Save(task with { State = DotTaskState.Ready, Result = answer,
                        Error = answer is null ? "Task was interrupted; its external effects were not replayed. Inspect the topic." : null });
                    return;
                }
                if (!ManagedChatRun.IsTerminal(run.Status)) return;
                await Save(task with
                {
                    State = DotTaskState.Ready,
                    Result = run.Status == ManagedChatRunStatus.Completed ? run.Result : null,
                    Error = run.Status == ManagedChatRunStatus.Completed && !string.IsNullOrWhiteSpace(run.Result)
                        ? null : run.Error ?? $"Task ended with {run.Status} and no answer."
                });
                liveRuns.Remove(task.Id);
                break;
            }
            case DotTaskState.Ready:
            {
                var parent = await OpenAsync(root, task.DotChatId, saved, token);
                if (parent is null || !parent.Runtime.IsDotRoot)
                {
                    await Save(task with { State = DotTaskState.DeliveryFailed });
                    return;
                }
                if (parent.IsBusy || parent.Elicitation.Pending.Count != 0) return;
                // The result turn is admitted through the same gate as ordinary input.
                var message = ResultMessage(task);
                await Save(task with { State = DotTaskState.Delivering });
                var started = chats.TryStartDotResult(task.DotChatId, task.TopicChatId, task.Topic, message);
                if (started is null) { await Save(task); return; }
                liveDeliveries.Add(task.Id);
                await Save(task with { State = DotTaskState.Delivering, DeliveryRunId = started.Value });
                break;
            }
            case DotTaskState.Delivering:
            {
                if (!liveDeliveries.Contains(task.Id) || task.DeliveryRunId is not Guid id || chats.GetManagedRunSnapshot(id) is not { } delivery)
                {
                    liveDeliveries.Remove(task.Id);
                    // A completed stable checkpoint proves the event was consumed. Otherwise retain the result for manual inspection.
                    var doc = await saved.GetAsync(root, task.DotChatId, token);
                    var consumed = FindRecordedAnswer(doc, ResultMessage(task)) is not null;
                    await Save(task with { State = consumed ? DotTaskState.Delivered : DotTaskState.DeliveryFailed });
                    return;
                }
                if (!ManagedChatRun.IsTerminal(delivery.Status)) return;
                var completed = delivery.Status == ManagedChatRunStatus.Completed &&
                    FindRecordedAnswer(await saved.GetAsync(root, task.DotChatId, token), ResultMessage(task)) is not null;
                await Save(task with { State = completed ? DotTaskState.Delivered : DotTaskState.DeliveryFailed });
                liveDeliveries.Remove(task.Id);
                break;
            }
        }
    }

    internal static DotDeliveryMessage RequestMessage(DotTask task) =>
        new(new DotDeliveryMetadata(task.Id, DotDeliveryKind.Request, task.Topic,
            OriginalUserMessage: task.OriginalUserMessage), task.Request);

    internal static string? FindRecordedAnswer(SavedChatDocument? document, DotDeliveryMessage input)
    {
        if (document is null) return null;
        var start = document.Messages.FindIndex(m => m.Role == AppChatRole.User && !m.IsCanceled &&
            m.AgentId?.StartsWith("chat:", StringComparison.OrdinalIgnoreCase) == true &&
            (m.DotDelivery is { } delivery
                ? delivery.TaskId == input.Metadata.TaskId && delivery.Kind == input.Metadata.Kind
                : m.Content == input.ModelText));
        if (start < 0) return null;
        return document.Messages.Skip(start + 1).TakeWhile(m => m.Role != AppChatRole.User)
            .LastOrDefault(m => m.Role == AppChatRole.Assistant && !m.IsCanceled && !string.IsNullOrWhiteSpace(m.Content) && !m.Content.StartsWith("Agent runtime error:", StringComparison.Ordinal))?.Content;
    }

    internal static DotDeliveryMessage ResultMessage(DotTask task) =>
        new(new DotDeliveryMetadata(task.Id, task.Error is null ? DotDeliveryKind.Result : DotDeliveryKind.Failed,
            task.Topic, task.Request, string.IsNullOrWhiteSpace(task.OriginalUserMessage) ? null : BoundedResult(task.OriginalUserMessage)),
            task.Error ?? BoundedResult(task.Result));

    private static string BoundedResult(string? result) => result is { Length: > 12000 }
        ? result[..12000] + "\n[Result truncated for Dot context; the full answer is in the topic chat.]"
        : result ?? "";
}
