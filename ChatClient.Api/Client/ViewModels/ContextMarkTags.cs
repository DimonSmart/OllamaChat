using ChatClient.Domain.Models;

namespace ChatClient.Api.Client.ViewModels;

internal sealed record ContextMarkTag(Guid EventId, ChatContextMarkEvent Mark, long Count, bool IsReplaced, string Details)
{
    public string Label => Mark.IsRewind ? "Rewind to" : IsReplaced ? "Previous mark" : "Mark";
    public string AccessibleLabel => $"{(Mark.IsRewind ? "Rewind to" : IsReplaced ? "Previous context mark" : "Context mark")} {Mark.Name}; {Count} successful transitions";
}

/// <summary>Attaches immutable audit events to their message; never mutates the transcript.</summary>
internal sealed class ContextMarkTags
{
    private readonly Dictionary<Guid, List<ContextMarkTag>> byMessage = [];
    private readonly HashSet<Guid> attached = [];

    public ContextMarkTags(IEnumerable<AppChatMessageViewModel> messages)
    {
        var rows = messages.ToArray();
        var events = rows.Where(m => m.ContextMarkEvent is not null).Select(m => m.ContextMarkEvent!).ToArray();
        var counts = events.GroupBy(m => (m.Name, m.CreatedAtUtc)).ToDictionary(g => g.Key, g => g.Max(m => m.GotoCount));
        var current = events.Where(m => !m.IsRewind).GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Max(m => m.CreatedAtUtc), StringComparer.OrdinalIgnoreCase);
        var messageIds = rows.Where(m => m.Role != AppChatRole.System).Select(m => m.Id).ToHashSet();
        Guid? previous = null;
        foreach (var row in rows)
        {
            if (row.Role != AppChatRole.System)
            { previous = row.Id; continue; }
            if (row.ContextMarkEvent is not { } mark)
                continue;
            // Old audit records lack the anchor. Attach them to the previous message, but never
            // silently relocate a new tag if its actual message was deleted.
            var anchor = mark.TranscriptMessageId ?? previous;
            if (anchor is not Guid id || !messageIds.Contains(id))
                continue;
            var count = mark.IsRewind ? mark.GotoCount : counts[(mark.Name, mark.CreatedAtUtc)];
            var replaced = !mark.IsRewind && current.TryGetValue(mark.Name, out var latest) && latest != mark.CreatedAtUtc;
            if (!byMessage.TryGetValue(id, out var tags))
                byMessage[id] = tags = [];
            tags.Add(new(row.Id, mark, count, replaced, row.Content));
            attached.Add(row.Id);
        }
    }

    public IReadOnlyList<ContextMarkTag> For(Guid messageId) => byMessage.TryGetValue(messageId, out var tags) ? tags : [];
    public bool IsAttached(Guid eventId) => attached.Contains(eventId);
}
