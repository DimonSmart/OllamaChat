using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services.Scheduling;

/// <summary>Host-owned delivery of timer inputs. Quartz never waits for a model turn.</summary>
public sealed class ChatWakeupDispatcher(
    ChatManager chats, ISavedChatService savedChats, IScheduledTaskRepository repository,
    ScheduledTaskRuntimeState state, TimeProvider clock, ILogger<ChatWakeupDispatcher> logger) : IHostedService
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, Task> inFlight = [];
    private readonly Dictionary<Guid, long> deliveringRevision = [];
    private readonly Dictionary<Guid, (long Generation, DateTimeOffset FiredAt)> deferred = [];
    private readonly CancellationTokenSource stopping = new();
    public event Action? Changed;

    public bool HasWork
    {
        get { lock (gate) return inFlight.Count != 0 || state.HasFutureChatDelivery(clock.GetUtcNow()); }
    }

    public bool IsPending(Guid id) { lock (gate) return inFlight.ContainsKey(id); }

    // One queued or active occurrence per timer. Other timers/chats can execute independently.
    public bool Enqueue(Guid id, long generation, DateTimeOffset firedAt)
    {
        lock (gate)
        {
            if (stopping.IsCancellationRequested ||
                state.Get(id) is not { Enabled: true, ChatDelivery: { } delivery } current ||
                current.Generation != generation)
                return false;
            if (inFlight.ContainsKey(id))
            {
                // A rescheduled one-shot may become due before the old turn completes.
                // Keep that newer definition; same-revision ticks remain coalesced.
                if (deliveringRevision[id] != current.Revision)
                {
                    deferred[id] = (generation, firedAt);
                    return true;
                }
                return false;
            }
            if (inFlight.Count >= 64)
                return false;
            deliveringRevision[id] = current.Revision;
            inFlight[id] = Task.Run(() => DeliverAsync(id, generation, current.Revision, delivery, firedAt, stopping.Token));
        }
        NotifyChanged();
        return true;
    }

    private bool Current(Guid id, long generation, long revision) =>
        state.Get(id) is { Enabled: true, ChatDelivery: not null } current &&
        current.Generation == generation && current.Revision == revision;

    private async Task DeliverAsync(Guid id, long generation, long revision, ScheduledChatDelivery delivery,
        DateTimeOffset firedAt, CancellationToken token)
    {
        var outcome = "Skipped";
        string? details = null;
        try
        {
            // Wait for the chat to be idle without occupying its runtime or queueing model calls.
            // A disabled, edited or deleted timer cannot start its stale delivery.
            while (Current(id, generation, revision))
            {
                token.ThrowIfCancellationRequested();
                var chat = chats.GetSession(delivery.ChatId);
                if (chat is { IsClosing: true } || chat?.IsBusy == true || chat?.Elicitation.Pending.Count > 0 ||
                    chat?.Runtime.PendingToolApproval is not null)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), token);
                    continue;
                }

                if (!await savedChats.IsAutoSaveEnabledAsync(token))
                    throw new InvalidOperationException("Automatic chat saving is disabled.");
                var saved = await savedChats.GetAsync(delivery.StorageRoot, delivery.ChatId, token)
                    ?? throw new InvalidOperationException("The saved chat is missing. It will not be recreated.");
                if (chat is null)
                    chat = await chats.RestoreAsync(saved, token);

                Task? turn = null;
                // Keep the validation and admission atomic with timer edits and removal.
                await state.Gate.WaitAsync(token);
                try
                {
                    if (Current(id, generation, revision))
                    {
                        var input = $"[Scheduled task: {id:D}; fired at {firedAt:O}]\n{delivery.Prompt}";
                        turn = chats.TryStartTimerTurn(delivery.ChatId, id, input, token);
                    }
                }
                finally { state.Gate.Release(); }
                if (turn is null)
                {
                    if (!Current(id, generation, revision))
                        break;
                    await Task.Delay(TimeSpan.FromMilliseconds(500), token);
                    continue;
                }
                await turn;
                outcome = token.IsCancellationRequested ? "Canceled" :
                    chat.Runtime.RequiresReset ? "Failed" :
                    chat.Runtime.PendingToolApproval is not null ? "Awaiting approval" : "Completed";
                break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { outcome = "Canceled"; }
        catch (Exception ex)
        {
            outcome = "Failed";
            details = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            logger.LogWarning(ex, "Chat wakeup {TimerId} failed.", id);
        }
        finally
        {
            try
            {
                // Journal metadata is independent of task revision and of model state.
                await state.Gate.WaitAsync(CancellationToken.None);
                try
                {
                    await repository.UpdateAsync(items =>
                    {
                        if (items.FirstOrDefault(x => x.Id == id) is { } task)
                        {
                            task.ChatRunHistory ??= [];
                            task.ChatRunHistory.Add(new(firedAt, clock.GetUtcNow(), outcome, details));
                            if (task.ChatRunHistory.Count > 200)
                                task.ChatRunHistory.RemoveRange(0, task.ChatRunHistory.Count - 200);
                        }
                        return true;
                    }, CancellationToken.None);
                }
                finally { state.Gate.Release(); }
            }
            catch (Exception ex) { logger.LogError(ex, "Could not journal chat wakeup {TimerId}", id); }
            (long Generation, DateTimeOffset FiredAt)? next = null;
            lock (gate)
            {
                inFlight.Remove(id);
                deliveringRevision.Remove(id);
                if (deferred.Remove(id, out var item))
                    next = item;
            }
            if (next is { } queued)
                Enqueue(id, queued.Generation, queued.FiredAt);
            NotifyChanged();
        }
    }

    private void NotifyChanged()
    {
        if (Changed is not { } subscribers)
            return;
        foreach (Action subscriber in subscribers.GetInvocationList())
            try
            { subscriber(); }
            catch (Exception ex) { logger.LogDebug(ex, "Wakeup observer failed"); }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task[] tasks;
        lock (gate)
        { stopping.Cancel(); tasks = inFlight.Values.ToArray(); }
        await Task.WhenAll(tasks).WaitAsync(cancellationToken);
    }
}
