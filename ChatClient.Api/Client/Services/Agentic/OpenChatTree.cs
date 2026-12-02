namespace ChatClient.Api.Client.Services.Agentic;

public static class OpenChatTree
{
    public sealed record Row<T>(T Item, int Depth, bool HasChildren);

    public static IReadOnlyList<Row<T>> Build<T>(
        IReadOnlyList<T> items,
        Func<T, Guid> getId,
        Func<T, Guid?> getParentId,
        IReadOnlySet<Guid> collapsed)
    {
        var ids = items.Select(getId).ToHashSet();
        var roots = new List<T>();
        var children = new Dictionary<Guid, List<T>>();

        foreach (var item in items)
        {
            var id = getId(item);
            if (getParentId(item) is Guid parentId && parentId != id && ids.Contains(parentId))
            {
                if (!children.TryGetValue(parentId, out var branch))
                    children[parentId] = branch = [];
                branch.Add(item);
            }
            else
            {
                roots.Add(item);
            }
        }

        var visible = new List<Row<T>>(items.Count);
        var visited = new HashSet<Guid>();

        void Visit(T item, int depth, bool isVisible)
        {
            var id = getId(item);
            if (!visited.Add(id))
                return;

            var hasChildren = children.TryGetValue(id, out var branch) && branch.Count > 0;
            if (isVisible)
                visible.Add(new Row<T>(item, depth, hasChildren));

            if (!hasChildren)
                return;

            // Visit hidden descendants too, so cycle recovery never promotes them to roots.
            var showChildren = isVisible && !collapsed.Contains(id);
            foreach (var child in branch!)
                Visit(child, depth + 1, showChildren);
        }

        foreach (var root in roots)
            Visit(root, 0, true);

        // Recover malformed rootless cycles without duplicating reachable nodes.
        foreach (var item in items)
            if (!visited.Contains(getId(item)))
                Visit(item, 0, true);

        return visible;
    }
}
