using ChatClient.Api.Client.Services.Agentic;

namespace ChatClient.Tests;

public sealed class ChatNavigationIndexTests
{
    private static readonly DateTime Today = new(2026, 12, 23);
    private static DateTime At(int days) => Today.AddDays(days).AddHours(12).ToUniversalTime();

    [Fact]
    public void MergeKeepsOneIdentityAndLiveStateWithSavedHistory()
    {
        var id = Guid.NewGuid();
        var saved = new ChatNavigationIndex.Entry(id, null, "Old", "Assistant", At(-1), true, false);
        var live = saved with { Title = "Current", Live = true, Saved = false, Status = OpenChatStatus.Running, UpdatedAtUtc = At(0) };
        var row = Assert.Single(ChatNavigationIndex.Build([saved], [live], null, new HashSet<Guid>(), Today));
        Assert.Equal("Today", row.Group);
        Assert.Equal("Current", row.Entry.Title);
        Assert.True(row.Entry.Saved);
        Assert.True(row.Entry.Live);
        Assert.Equal(OpenChatStatus.Running, row.Entry.Status);
    }

    [Fact]
    public void RecentChildKeepsOlderParentAndHiddenStatusTogether()
    {
        var parent = Guid.NewGuid();
        var child = Guid.NewGuid();
        var root = new ChatNavigationIndex.Entry(parent, null, "Old project", "Assistant", At(-30), true, false);
        var worker = new ChatNavigationIndex.Entry(child, parent, "Worker", "Coder", At(0), false, true, OpenChatStatus.WaitingForUser);
        var earlier = new ChatNavigationIndex.Entry(Guid.NewGuid(), null, "Yesterday", "Assistant", At(-1), true, false);
        var rows = ChatNavigationIndex.Build([root, earlier], [worker], null, new HashSet<Guid> { parent }, Today);
        Assert.Equal(2, rows.Count);
        Assert.Equal("Today", rows[0].Group);
        Assert.Equal(1, rows[0].Hidden.Waiting);
        Assert.Equal("Yesterday", rows[1].Group);
        var search = ChatNavigationIndex.Build([root, earlier], [worker], "coder", new HashSet<Guid> { parent }, Today);
        Assert.Equal([parent, child], search.Select(row => row.Entry.Id).ToArray());
        Assert.Equal(1, search[1].Depth);
    }

    [Fact]
    public void WorkspacePathBelongsToTheLiveInstanceAndNeverFallsBackToStaleSavedPath()
    {
        var id = Guid.NewGuid();
        var saved = new ChatNavigationIndex.Entry(id, null, "Old", "Assistant", At(-1), true, false,
            WorkspacePath: Path.Combine(Path.GetTempPath(), "saved-workspace"));
        var live = saved with { Live = true, Saved = false, WorkspacePath = Path.Combine(Path.GetTempPath(), "live-workspace") };
        var row = Assert.Single(ChatNavigationIndex.Build([saved], [live], null, new HashSet<Guid>(), Today));
        Assert.Equal(live.WorkspacePath, row.Entry.WorkspacePath);
        var noWorkspace = live with { WorkspacePath = null };
        row = Assert.Single(ChatNavigationIndex.Build([saved], [noWorkspace], null, new HashSet<Guid>(), Today));
        Assert.Null(row.Entry.WorkspacePath);
        row = Assert.Single(ChatNavigationIndex.Build([saved], [], null, new HashSet<Guid>(), Today));
        Assert.Equal(saved.WorkspacePath, row.Entry.WorkspacePath);
    }

    [Fact]
    public void MissingParentAndCycleRemainVisible()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var rows = ChatNavigationIndex.Build([], [
            new(a, b, "a", "", At(0), false, true),
            new(b, a, "b", "", At(0), false, true),
            new(Guid.NewGuid(), Guid.NewGuid(), "orphan", "", At(-10), true, false)
        ], null, new HashSet<Guid>(), Today);
        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, row => row.Group == "Earlier");
    }
}
