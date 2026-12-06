using ChatClient.Domain.Models;

namespace ChatClient.Api.Client.Services;

// Transient UI projection, never part of a saved agent definition.
public sealed record AgentHierarchyRow<T>(string Label, string FullName, int Depth,
    IReadOnlyList<string> Ancestors, T? Item, int Count) where T : class
{
    public bool IsGroup => Item is null;
}

public static class AgentHierarchy
{
    public static IReadOnlyList<AgentHierarchyRow<T>> Build<T>(
        IEnumerable<T> items, Func<T, string> name, Func<T, string?> description,
        string? search = null, Func<T, bool>? hierarchical = null) where T : class
    {
        var root = new Node<T>();
        var query = search?.Trim() ?? string.Empty;
        foreach (var item in items)
        {
            var fullName = name(item);
            if (query.Length > 0 &&
                !fullName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !(description(item)?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                continue;

            // Existing malformed legacy names remain visible and editable; do not migrate them.
            var segments = hierarchical?.Invoke(item) != false &&
                AgentNameRules.TryNormalize(fullName, out var normalized)
                ? normalized.Split('/') : new[] { fullName };
            var node = root;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                if (!node.Groups.TryGetValue(segments[i], out var child))
                    node.Groups.Add(segments[i], child = new Node<T>());
                node = child;
                node.Count++;
            }
            node.Items.Add((segments[^1], fullName, item));
        }

        var rows = new List<AgentHierarchyRow<T>>();
        Append(root, [], rows);
        return rows;
    }

    private static void Append<T>(Node<T> node, string[] ancestors, List<AgentHierarchyRow<T>> rows) where T : class
    {
        var entries = node.Groups.Select(g => (Label: g.Key, Group: (Node<T>?)g.Value, FullName: string.Empty, Item: (T?)null))
            .Concat(node.Items.Select(i => (i.Label, Group: (Node<T>?)null, i.FullName, Item: (T?)i.Item)))
            .OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Label, StringComparer.Ordinal)
            .ThenBy(x => x.Group is null);
        foreach (var entry in entries)
        {
            if (entry.Group is { } group)
            {
                var path = ancestors.Length == 0 ? entry.Label : $"{ancestors[^1]}/{entry.Label}";
                rows.Add(new(entry.Label, path, ancestors.Length, ancestors, null, group.Count));
                Append(group, [.. ancestors, path], rows);
            }
            else
                rows.Add(new(entry.Label, entry.FullName, ancestors.Length, ancestors, entry.Item, 0));
        }
    }

    private sealed class Node<T> where T : class
    {
        public Dictionary<string, Node<T>> Groups { get; } = new(StringComparer.Ordinal);
        public List<(string Label, string FullName, T Item)> Items { get; } = [];
        public int Count { get; set; }
    }
}
