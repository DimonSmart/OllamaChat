using System.Collections.Concurrent;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services.Scheduling;

public sealed class ScheduledTaskRuntimeState
{
    // Serializes persisted updates and the acceptance of diagnostic firings.
    public SemaphoreSlim Gate { get; } = new(1, 1);
    private readonly ConcurrentDictionary<Guid, TimerState> _timers = new();
    private readonly ConcurrentDictionary<Guid, string> _cleanup = new();

    public sealed class TimerState
    {
        public bool Enabled { get; init; }
        public long Generation { get; init; }
        public string Name { get; init; } = "";
        public ScheduledChatDelivery? ChatDelivery { get; init; }
        public long Revision { get; init; }
        public DateTimeOffset? OnceAtUtc { get; init; }
        public DateTimeOffset? LastFiredUtc { get; set; }
        private long nextTicks;
        public DateTimeOffset? NextFireUtc
        {
            get { var ticks = Interlocked.Read(ref nextTicks); return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero); }
            set => Interlocked.Exchange(ref nextTicks, value?.UtcTicks ?? 0);
        }
        public string? Error { get; set; }
    }

    public bool HasFutureChatDelivery(DateTimeOffset now) => _timers.Values.Any(s =>
        s.Enabled && s.ChatDelivery is not null && s.Error is null && s.NextFireUtc is { } next && next > now);

    public DateTimeOffset? NextWakeupForChat(Guid chatId) =>
        _timers.Values.Where(t => t.Enabled && t.ChatDelivery?.ChatId == chatId && t.Error is null)
            .Select(t => t.NextFireUtc).Where(t => t.HasValue).Min();

    public TimerState? Get(Guid id) => _timers.GetValueOrDefault(id);
    public void Set(Guid id, TimerState state) => _timers[id] = state;
    public void Remove(Guid id) => _timers.TryRemove(id, out _);
    public void MarkCleanup(Guid id, string error) => _cleanup[id] = error;
    public void ClearCleanup(Guid id) => _cleanup.TryRemove(id, out _);
    public IReadOnlyList<Guid> PendingCleanup() => _cleanup.Keys.Order().ToArray();

    public async Task<(bool Valid, string? Name)> TryRecordAsync(
        Guid id, long generation, DateTimeOffset fired, CancellationToken cancellationToken, DateTimeOffset? next = null)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            if (!_timers.TryGetValue(id, out var state) || !state.Enabled ||
                state.Generation != generation)
                return (false, null);
            if (state.LastFiredUtc is null || fired > state.LastFiredUtc.Value)
                state.LastFiredUtc = fired;
            state.NextFireUtc = next;
            return (true, state.Name);
        }
        finally { Gate.Release(); }
    }
}
