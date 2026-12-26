using ChatClient.Api.Services.Dreaming;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Client.Services;

public sealed record MemoryTopic(SavedChatSummary Chat, IReadOnlyList<DreamingEpisode> Memories);

internal sealed record MemoryTimelineRow(Guid ChatId, string ChatTitle, IReadOnlyList<AppChatMessage> Messages,
    DreamingEpisode? Memory = null, DreamingFragment? Fragment = null)
{
    internal IEnumerable<string> RoutingDetails => Messages.Select(m => DotMessagePresentation.Parse(m.Role, m.AgentId, m.Content)?.RawText).OfType<string>();
    internal Guid FirstMessageId => Messages[0].Id;
    internal DateTime Timestamp => Messages[0].MsgDateTime;
    internal string Excerpt => string.Join("\n", Messages.Take(2).Select(m =>
    {
        var text = (DotMessagePresentation.Parse(m.Role, m.AgentId, m.Content)?.VisibleText ?? DreamingEpisodes.VisibleText(m)).Trim();
        return $"{m.Role}: {text[..Math.Min(text.Length, 280)]}{(text.Length > 280 ? "…" : "")}";
    }));
}

/// <summary>Read-only projection of saved originals and validated published memories. No second history store.</summary>
internal static class MemoryBrowserProjection
{
    internal static IReadOnlyList<SavedChatSummary> Roots(IReadOnlyList<SavedChatSummary> chats)
    {
        var ids = chats.Select(c => c.Id).ToHashSet();
        var parents = chats.Where(c => c.ParentChatId.HasValue).Select(c => c.ParentChatId!.Value).ToHashSet();
        return chats.Where(c => c.ParentChatId is not Guid parent || !ids.Contains(parent))
            .OrderByDescending(c => parents.Contains(c.Id))
            .ThenByDescending(c => c.UpdatedAtUtc).ToArray();
    }

    internal static IReadOnlyList<SavedChatSummary> Family(IReadOnlyList<SavedChatSummary> chats, Guid rootId)
    {
        var root = chats.FirstOrDefault(c => c.Id == rootId);
        if (root is null) return [];
        List<SavedChatSummary> family = [root];
        var seen = new HashSet<Guid> { root.Id };
        var children = chats.ToLookup(c => c.ParentChatId);
        for (var i = 0; i < family.Count; i++)
            foreach (var child in children[family[i].Id].OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase))
                if (seen.Add(child.Id)) family.Add(child);
        return family;
    }

    internal static IReadOnlyList<MemoryTimelineRow> Timeline(SavedChatDocument chat, IReadOnlyList<DreamingEpisode> memories)
    {
        var valid = DreamingEpisodes.Unambiguous(memories);
        var owners = valid.SelectMany(e => e.MessageIds.Select(id => (id, e))).ToDictionary(x => x.id, x => x.e);
        var fragments = DreamingEpisodes.Fragments(chat.Messages.Select(m => m.Id), owners);
        List<MemoryTimelineRow> rows = [];
        for (var i = 0; i < chat.Messages.Count;)
        {
            var message = chat.Messages[i];
            if (fragments.TryGetValue(message.Id, out var fragment))
            {
                rows.Add(new(chat.Id, chat.Title, chat.Messages.Skip(i).Take(fragment.MessageCount).ToArray(), owners[message.Id], fragment));
                i += fragment.MessageCount;
                continue;
            }

            // Preserve each ordinary user turn and keep intervening unarchived
            // messages in their original positions. Hidden runtime system
            // instructions are not presented as conversation text.
            if (message.Role == AppChatRole.System || owners.ContainsKey(message.Id))
            {
                i++;
                continue;
            }
            var end = i + 1;
            while (end < chat.Messages.Count && chat.Messages[end].Role == AppChatRole.Assistant && !owners.ContainsKey(chat.Messages[end].Id))
                end++;
            rows.Add(new(chat.Id, chat.Title, chat.Messages.Skip(i).Take(end - i).ToArray()));
            i = end;
        }
        return rows;
    }

    internal static IReadOnlyList<MemoryTimelineRow> MergeTimelines(IEnumerable<MemoryTimelineRow> rows) =>
        rows.OrderBy(r => r.Timestamp).ThenBy(r => r.ChatId).ToArray();

    internal static bool Matches(MemoryTopic topic, string query) =>
        string.IsNullOrWhiteSpace(query) || topic.Chat.Title.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ||
        topic.Memories.Any(m => Matches(m, query));

    internal static bool Matches(DreamingEpisode memory, string query) =>
        string.IsNullOrWhiteSpace(query) || memory.Title.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ||
        memory.Summary.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);
}
