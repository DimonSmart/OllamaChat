using ChatClient.Api.Client.Services.Agentic;

namespace ChatClient.Tests;

public class OpenChatTreeTests
{
    private sealed record Chat(Guid Id, Guid? ParentId = null, OpenChatStatus Status = OpenChatStatus.Idle);

    private static IReadOnlyList<OpenChatTree.Row<Chat>> Build(Chat[] chats, params Guid[] collapsed) =>
        OpenChatTree.Build(chats, chat => chat.Id, chat => chat.ParentId, collapsed.ToHashSet());

    [Fact]
    public void CollapsingRoot_HidesAllDescendantsWithoutPromotingThem()
    {
        var root = new Chat(Guid.NewGuid());
        var child = new Chat(Guid.NewGuid(), root.Id);
        var grandchild = new Chat(Guid.NewGuid(), child.Id);
        var independent = new Chat(Guid.NewGuid());
        Chat[] chats = [root, child, grandchild, independent];

        var rows = Build(chats, root.Id);

        Assert.Equal(new[] { root, independent }, rows.Select(row => row.Item));
        Assert.True(rows[0].HasChildren);
        Assert.Equal(new[] { root, child, grandchild, independent }, Build(chats).Select(row => row.Item));
        Assert.Equal(new[] { 0, 1, 2, 0 }, Build(chats).Select(row => row.Depth));
    }

    [Fact]
    public void CollapsingNestedBranch_HidesOnlyItsDescendantsIncludingNewChats()
    {
        var root = new Chat(Guid.NewGuid());
        var child = new Chat(Guid.NewGuid(), root.Id);
        var grandchild = new Chat(Guid.NewGuid(), child.Id);
        var sibling = new Chat(Guid.NewGuid(), root.Id);
        var newGrandchild = new Chat(Guid.NewGuid(), child.Id);

        var rows = Build([grandchild, root, child, sibling, newGrandchild], child.Id);

        Assert.Equal(new[] { root, child, sibling }, rows.Select(row => row.Item));
        Assert.Equal(new[] { 0, 1, 1 }, rows.Select(row => row.Depth));
        Assert.True(rows[1].HasChildren);
    }

    [Fact]
    public void MissingParent_PromotesChildAndRestoresNestingWhenReopened()
    {
        var parent = new Chat(Guid.NewGuid());
        var child = new Chat(Guid.NewGuid(), parent.Id);
        var grandchild = new Chat(Guid.NewGuid(), child.Id);

        Assert.Equal(new[] { 0, 1 }, Build([child, grandchild]).Select(row => row.Depth));
        var restored = Build([child, grandchild, parent]);
        Assert.Equal(new[] { parent, child, grandchild }, restored.Select(row => row.Item));
        Assert.Equal(new[] { 0, 1, 2 }, restored.Select(row => row.Depth));
    }

    [Fact]
    public void RootlessCycle_IsRecoveredOnceAndCanBeCollapsed()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var first = new Chat(firstId, secondId);
        var second = new Chat(secondId, firstId);
        var child = new Chat(Guid.NewGuid(), secondId);
        Chat[] chats = [first, second, child];

        Assert.Equal(chats, Build(chats).Select(row => row.Item));
        Assert.Equal(new[] { 0, 1, 2 }, Build(chats).Select(row => row.Depth));
        Assert.Equal(first, Assert.Single(Build(chats, first.Id)).Item);
    }
    [Fact]
    public void HiddenStates_IncludeAllDescendantsButExcludeParentAndUnrelatedChats()
    {
        var root = new Chat(Guid.NewGuid(), Status: OpenChatStatus.Error);
        var waiting = new Chat(Guid.NewGuid(), root.Id, OpenChatStatus.WaitingForUser);
        var error = new Chat(Guid.NewGuid(), waiting.Id, OpenChatStatus.Error);
        var running = new Chat(Guid.NewGuid(), root.Id, OpenChatStatus.Running);
        var dependency = new Chat(Guid.NewGuid(), running.Id, OpenChatStatus.WaitingForDependency);
        var unrelated = new Chat(Guid.NewGuid(), Status: OpenChatStatus.WaitingForUser);
        Chat[] chats = [root, waiting, error, running, dependency, unrelated];
        var children = chats.Where(chat => chat.ParentId.HasValue).ToLookup(chat => chat.ParentId!.Value);

        Assert.Equal(new OpenChatTree.HiddenStates(1, 1, 2),
            OpenChatTree.SummarizeDescendants(root.Id, children, chat => chat.Id, chat => chat.Status));
    }

    [Fact]
    public void SelectingNewChild_RevealsItsAncestorsOnly()
    {
        var root = new Chat(Guid.NewGuid());
        var parent = new Chat(Guid.NewGuid(), root.Id);
        var child = new Chat(Guid.NewGuid(), parent.Id);
        var unrelated = new Chat(Guid.NewGuid());
        Chat[] chats = [root, parent, child, unrelated];
        var collapsed = new HashSet<Guid> { root.Id, parent.Id, unrelated.Id };

        OpenChatTree.ExpandAncestors(chats, chat => chat.Id, chat => chat.ParentId, child.Id, collapsed);

        Assert.Equal(unrelated.Id, Assert.Single(collapsed));
        Assert.Contains(Build(chats, collapsed.ToArray()), row => row.Item == child && row.Depth == 2);
    }
}
