using ChatClient.Api.Services.Dreaming;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Client.Services;

public sealed record MemoryTopic(SavedChatSummary Chat, IReadOnlyList<DreamingEpisode> Memories);

internal sealed record MemoryTimelineRow(Guid ChatId, string ChatTitle, IReadOnlyList<AppChatMessage> Messages,
    DreamingEpisode? Memory = null, DreamingFragment? Fragment = null)
{
    internal IEnumerable<string> RoutingDetails => Messages.Select(m => ToDotMessagePresentation.Project(m)?.RawText).OfType<string>();
    internal Guid FirstMessageId => Messages[0].Id;
    internal DateTime Timestamp => Messages[0].MsgDateTime;
    internal string Excerpt => string.Join("\n", Messages.Take(2).Select(m =>
    {
        var text = (ToDotMessagePresentation.Project(m)?.VisibleText ?? DreamingEpisodes.VisibleText(m)).Trim();
        return $"{m.Role}: {text[..Math.Min(text.Length, 280)]}{(text.Length > 280 ? "…" : "")}";
    }));
}

/// <summary>Read-only projection of saved originals and validated published memories. No second history store.</summary>
internal static class MemoryBrowserProjection
{
    internal static IReadOnlyList<SavedChatSummary> Roots(IReadOnlyList<SavedChatSummary> chats) =>
        BuildTree(chats).Where(row => row.Depth == 0)
            .OrderByDescending(row => row.HasChildren)
            .ThenByDescending(row => row.Item.UpdatedAtUtc)
            .Select(row => row.Item).ToArray();

    internal static IReadOnlyList<SavedChatSummary> Family(IReadOnlyList<SavedChatSummary> chats, Guid rootId)
    {
        var tree = BuildTree(chats);
        var start = tree.ToList().FindIndex(row => row.Item.Id == rootId);
        if (start < 0)
            return [];
        var root = tree[start];
        // The shared tree keeps descendants contiguous. Order by depth for the map,
        // preserving sibling title order within each level.
        return tree.Skip(start + 1).TakeWhile(row => row.Depth > root.Depth)
            .Prepend(root).OrderBy(row => row.Depth).Select(row => row.Item).ToArray();
    }

    private static IReadOnlyList<OpenChatTree.Row<SavedChatSummary>> BuildTree(IReadOnlyList<SavedChatSummary> chats) =>
        OpenChatTree.Build(chats.OrderBy(chat => chat.Title, StringComparer.OrdinalIgnoreCase).ThenBy(chat => chat.Id).ToArray(),
            chat => chat.Id, chat => chat.ParentChatId, new HashSet<Guid>());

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
