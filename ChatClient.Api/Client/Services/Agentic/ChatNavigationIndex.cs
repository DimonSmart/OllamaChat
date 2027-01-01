namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>A single projection of live and persisted conversations, keyed by chat identity.</summary>
public static class ChatNavigationIndex
{
    public sealed record Entry(Guid Id, Guid? ParentId, string Title, string Agent, DateTime UpdatedAtUtc,
        bool Saved, bool Live, OpenChatStatus Status = OpenChatStatus.Idle, bool CanStop = false, string? WorkspacePath = null);
    public sealed record Row(Entry Entry, int Depth, bool HasChildren, string? Group,
        OpenChatTree.HiddenStates Hidden);

    public static IReadOnlyList<Row> Build(IEnumerable<Entry> saved, IEnumerable<Entry> live,
        string? query, IReadOnlySet<Guid> collapsed, DateTime todayLocal)
    {
        var entries = saved.ToDictionary(item => item.Id);
        foreach (var item in live)
        {
            if (entries.TryGetValue(item.Id, out var previous))
                entries[item.Id] = item with
                {
                    Saved = true,
                    UpdatedAtUtc = item.UpdatedAtUtc > previous.UpdatedAtUtc
                    ? item.UpdatedAtUtc : previous.UpdatedAtUtc
                };
            else
                entries[item.Id] = item;
        }

        var sorted = entries.Values.OrderByDescending(item => item.UpdatedAtUtc).ThenBy(item => item.Id).ToArray();
        var children = sorted.Where(item => item.ParentId.HasValue).ToLookup(item => item.ParentId!.Value);
        // Keep a branch together, grouping its root by the most recent activity in that branch.
        var branchDates = sorted.ToDictionary(item => item.Id, item => item.UpdatedAtUtc);
        foreach (var item in sorted)
        {
            var current = item;
            var visited = new HashSet<Guid> { item.Id };
            while (current.ParentId is Guid parent && visited.Add(parent) && entries.TryGetValue(parent, out var ancestor))
            {
                if (branchDates[parent] < item.UpdatedAtUtc)
                    branchDates[parent] = item.UpdatedAtUtc;
                current = ancestor;
            }
        }

        sorted = sorted.OrderByDescending(item => branchDates[item.Id]).ThenBy(item => item.Id).ToArray();
        HashSet<Guid>? matching = null;
        if (!string.IsNullOrWhiteSpace(query))
        {
            var search = query.Trim();
            matching = [];
            foreach (var item in sorted.Where(item => item.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                         item.Agent.Contains(search, StringComparison.OrdinalIgnoreCase)))
            {
                var current = item;
                while (matching.Add(current.Id) && current.ParentId is Guid parent && entries.TryGetValue(parent, out var ancestor))
                    current = ancestor;
            }
        }

        var visible = matching is null ? sorted : sorted.Where(item => matching.Contains(item.Id)).ToArray();
        var tree = OpenChatTree.Build(visible, item => item.Id, item => item.ParentId,
            matching is null ? collapsed : new HashSet<Guid>());
        var result = new List<Row>(tree.Count);
        string? previousGroup = null;
        foreach (var row in tree)
        {
            string? group = null;
            if (row.Depth == 0)
            {
                var next = DateGroup(branchDates[row.Item.Id].ToLocalTime().Date, todayLocal.Date);
                if (next != previousGroup)
                    group = next;
                previousGroup = next;
            }
            result.Add(new Row(row.Item, row.Depth, row.HasChildren, group,
                matching is null && collapsed.Contains(row.Item.Id)
                    ? OpenChatTree.SummarizeDescendants(row.Item.Id, children, item => item.Id,
                        item => item.Live ? item.Status : OpenChatStatus.Idle)
                    : default));
        }
        return result;
    }

    private static string DateGroup(DateTime date, DateTime today) =>
        date >= today ? "Today" : date == today.AddDays(-1) ? "Yesterday" :
        date >= today.AddDays(-6) ? "Previous 7 days" : "Earlier";
}
