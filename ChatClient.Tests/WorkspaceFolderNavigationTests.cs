using ChatClient.Api.Services;

namespace ChatClient.Tests;

public sealed class WorkspaceFolderNavigationTests
{
    [Fact]
    public void FullyQualifiedWorkspacePathOnly()
    {
        Assert.Null(WorkspaceFolderNavigation.NormalizePath(null));
        Assert.Null(WorkspaceFolderNavigation.NormalizePath(" "));
        Assert.Null(WorkspaceFolderNavigation.NormalizePath("relative/workspace"));
        var path = Path.Combine(Path.GetTempPath(), "workspace with spaces");
        Assert.Equal(Path.GetFullPath(path), WorkspaceFolderNavigation.NormalizePath(path));
    }

    [Theory]
    [InlineData("http://localhost:5000", "http://127.0.0.1:5000", true, true)]
    [InlineData("http://127.0.0.1:5000", "http://[::1]:5000", true, true)]
    [InlineData("http://localhost:5000", "http://0.0.0.0:5000", true, false)]
    [InlineData("http://localhost:5000", "http://*:5000", true, false)]
    [InlineData("http://other-host:5000", "http://127.0.0.1:5000", true, false)]
    [InlineData("http://localhost:5000", "http://127.0.0.1:5000", false, false)]
    public void HostFolderLaunchRequiresLoopbackAndDesktop(string origin, string listen, bool desktop, bool expected) =>
        Assert.Equal(expected, WorkspaceFolderNavigation.CanOpenHostFolder(new Uri(origin), [listen], desktop));

    [Fact]
    public void UnknownOrNonlocalListenerDisablesHostFolderLaunch()
    {
        var origin = new Uri("http://localhost:5000");
        Assert.False(WorkspaceFolderNavigation.CanOpenHostFolder(origin, [], true));
        Assert.False(WorkspaceFolderNavigation.CanOpenHostFolder(origin, ["http://localhost:5000", "http://0.0.0.0:5001"], true));
    }
}
