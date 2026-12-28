using ChatClient.Api.Client.Services.Agentic;

namespace ChatClient.Tests;

public sealed class SessionWorkspaceAgentFileStoreTests
{
    [Fact]
    public async Task CliStoreRejectsTraversalAbsolutePathsAndSymlinks()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cli-file-boundary-{Guid.NewGuid():N}");
        var workspace = Path.Combine(root, "workspace");
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);
        try
        {
            var store = new SessionWorkspaceAgentFileStore(workspace, strictWorkspaceBoundary: true);
            await store.WriteAsync("valid.txt", "ok", TestContext.Current.CancellationToken);
            Assert.Equal("ok", await store.ReadAsync("valid.txt", TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                store.WriteAsync("../outside/escape.txt", "bad", TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                store.WriteAsync(Path.Combine(outside, "escape.txt"), "bad", TestContext.Current.CancellationToken));
            Assert.Throws<InvalidOperationException>(() => store.SetWorkspace(outside));
            var link = Path.Combine(workspace, "linked");
            try
            {
                Directory.CreateSymbolicLink(link, outside);
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                    store.WriteAsync("linked/escape.txt", "bad", TestContext.Current.CancellationToken));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // Some Windows test runners do not allow creating symbolic links.
            }
            Assert.False(File.Exists(Path.Combine(outside, "escape.txt")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task IsolatedStoreRejectsAnAncestorRedirectAfterOpening()
    {
        var root = Directory.CreateTempSubdirectory("workspace-ancestor-");
        try
        {
            var parent = Directory.CreateDirectory(Path.Combine(root.FullName, "parent")).FullName;
            var workspace = Directory.CreateDirectory(Path.Combine(parent, "workspace")).FullName;
            var outside = Directory.CreateDirectory(Path.Combine(root.FullName, "outside")).FullName;
            var outsideWorkspace = Directory.CreateDirectory(Path.Combine(outside, "workspace")).FullName;
            var store = new SessionWorkspaceAgentFileStore(workspace, strictWorkspaceBoundary: true);
            Directory.Move(parent, parent + "-original");
            try
            { Directory.CreateSymbolicLink(parent, outside); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException or IOException) { return; }
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync("escaped.txt", "no", TestContext.Current.CancellationToken));
            Assert.False(File.Exists(Path.Combine(outsideWorkspace, "escaped.txt")));
            // A new explicitly selected workspace may legitimately have a stable ancestor link.
            var stable = new SessionWorkspaceAgentFileStore(workspace, strictWorkspaceBoundary: true);
            await stable.WriteAsync("allowed.txt", "yes", TestContext.Current.CancellationToken);
            Assert.Equal("yes", await File.ReadAllTextAsync(Path.Combine(outsideWorkspace, "allowed.txt"), TestContext.Current.CancellationToken));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task SharedRootUsesTopicDefaultsAndExplicitSiblingPaths()
    {
        var baseDirectory = Directory.CreateTempSubdirectory("todot-file-access-");
        try
        {
            var root = Directory.CreateDirectory(Path.Combine(baseDirectory.FullName, "root")).FullName;
            var first = Directory.CreateDirectory(Path.Combine(root, "alpha")).FullName;
            var second = Directory.CreateDirectory(Path.Combine(root, "beta")).FullName;
            var outside = Directory.CreateDirectory(Path.Combine(baseDirectory.FullName, "other-dot")).FullName;
            var a = new SessionWorkspaceAgentFileStore(first, sharedRoot: root);
            var b = new SessionWorkspaceAgentFileStore(second, sharedRoot: root);
            var ct = TestContext.Current.CancellationToken;
            Assert.Equal(root, a.WorkspaceRootPath);
            Assert.Equal(first, a.WorkspacePath);
            await a.WriteAsync("notes.txt", "alpha evidence", ct);
            await b.WriteAsync("notes.txt", "beta evidence", ct);
            Assert.Equal("alpha evidence", await a.ReadAsync("notes.txt", ct));
            Assert.Equal("beta evidence", await b.ReadAsync("notes.txt", ct));
            Assert.Equal("beta evidence", await a.ReadAsync("@workspace/beta/notes.txt", ct));
            Assert.Equal("alpha evidence", await b.ReadAsync("@workspace/alpha/notes.txt", ct));
            Assert.Single(await a.ListChildrenAsync("", ct));
            Assert.Equal(new[] { "alpha", "beta" }, (await a.ListChildrenAsync("@workspace", ct)).Select(e => e.Name).Order().ToArray());
            Assert.Single(await a.SearchAsync("", "evidence", null, true, ct));
            Assert.Equal(2, (await a.SearchAsync("@workspace", "evidence", null, true, ct)).Count);
            await a.WriteAsync("@workspace/beta/shared.txt", "from alpha", ct);
            Assert.True(await b.FileExistsAsync("shared.txt", ct));
            Assert.True(await b.DeleteAsync("shared.txt", ct));
            await a.CreateDirectoryAsync("@workspace/beta/nested", ct);
            Assert.True(Directory.Exists(Path.Combine(second, "nested")));
            Assert.Throws<InvalidOperationException>(() => a.SetWorkspace(outside));
            Assert.Throws<UnauthorizedAccessException>(() => new SessionWorkspaceAgentFileStore(outside, sharedRoot: root));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => a.WriteAsync("@workspace/../other-dot/escape.txt", "bad", ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => a.WriteAsync(Path.Combine(outside, "escape.txt"), "bad", ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => a.WriteAsync("@workspace/../../escape.txt", "bad", ct));
            var link = Path.Combine(root, "alias");
            try
            {
                Directory.CreateSymbolicLink(link, outside);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException or IOException)
            {
                return; // Windows runners may not support creating links.
            }
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => a.WriteAsync("@workspace/alias/escape.txt", "bad", ct));
            Assert.False(File.Exists(Path.Combine(outside, "escape.txt")));
        }
        finally { baseDirectory.Delete(true); }
    }

    [Fact]
    public async Task SwitchingWorkspace_UsesNextRootWithoutChangingExistingOperationRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ollama-chat-file-access-{Guid.NewGuid():N}");
        var first = Path.Combine(root, "first");
        var second = Path.Combine(root, "second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(first, "first.txt"), "first", cancellationToken: TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(second, "second.txt"), "second", cancellationToken: TestContext.Current.CancellationToken);
            var store = new SessionWorkspaceAgentFileStore(first);

            Assert.Equal("first", await store.ReadAsync("first.txt", cancellationToken: TestContext.Current.CancellationToken));
            store.SetWorkspace(second);

            Assert.Null(await store.ReadAsync("first.txt", cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal("second", await store.ReadAsync("second.txt", cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(Path.GetFullPath(second), store.WorkspacePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
