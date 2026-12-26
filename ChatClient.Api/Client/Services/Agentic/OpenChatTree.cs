namespace ChatClient.Api.Client.Services.Agentic;

public static class OpenChatTree
{
    public sealed record Row<T>(T Item, int Depth, bool HasChildren);

    public readonly record struct HiddenStates(int Waiting, int Errors, int Running);

    public static HiddenStates SummarizeDescendants<T>(
        Guid root,
        ILookup<Guid, T> children,
        Func<T, Guid> getId,
        Func<T, OpenChatStatus> getStatus)
    {
        var visited = new HashSet<Guid> { root };
        var pending = new Stack<T>(children[root]);
        int waiting = 0, errors = 0, running = 0;
        while (pending.TryPop(out var child))
        {
            var id = getId(child);
            if (!visited.Add(id))
                continue;

            switch (getStatus(child))
            {
                case OpenChatStatus.WaitingForUser:
                    waiting++;
                    break;
                case OpenChatStatus.Error:
                    errors++;
                    break;
                case OpenChatStatus.Running:
                case OpenChatStatus.WaitingForDependency:
                    running++;
                    break;
            }

            foreach (var descendant in children[id])
                pending.Push(descendant);
        }
        return new HiddenStates(waiting, errors, running);
    }

    public static void ExpandAncestors<T>(
        IReadOnlyList<T> items,
        Func<T, Guid> getId,
        Func<T, Guid?> getParentId,
        Guid selectedId,
        ISet<Guid> collapsed)
    {
        var byId = items.ToDictionary(getId);
        var visited = new HashSet<Guid> { selectedId };
        while (byId.TryGetValue(selectedId, out var item) &&
               getParentId(item) is Guid parent && visited.Add(parent))
        {
            collapsed.Remove(parent);
            selectedId = parent;
        }
    }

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
