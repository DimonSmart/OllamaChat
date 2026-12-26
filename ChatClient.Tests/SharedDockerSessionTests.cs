using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services.Sandbox;
using ChatClient.Api.Services.ToDot;
using ChatClient.Application.Services.Sandbox;

namespace ChatClient.Tests;

public sealed class SharedDockerSessionTests
{
    [Fact]
    public void SharedWorkspaceIsDedicatedToTheRootAndRejectsOtherTopics()
    {
        var baseDirectory = Directory.CreateTempSubdirectory("todot-shared-");
        try
        {
            var owner = Guid.NewGuid();
            var root = ToDotRoutingPolicy.SharedWorkspaceRoot(baseDirectory.FullName, owner, create: true);
            var otherRoot = ToDotRoutingPolicy.SharedWorkspaceRoot(baseDirectory.FullName, Guid.NewGuid(), create: true);
            var first = ToDotRoutingPolicy.CreateWorkspace(root);
            var second = ToDotRoutingPolicy.CreateWorkspace(root);
            Assert.NotEqual(first, second);
            Assert.True(ToDotRoutingPolicy.IsSharedWorkspace(first, owner));
            Assert.Equal(root, ToDotRoutingPolicy.SharedWorkspaceRoot(baseDirectory.FullName, owner, create: false));
            Assert.Throws<ChatManagementException>(() => ToDotRoutingPolicy.ValidateExistingWorkspace(otherRoot, first));
        }
        finally { baseDirectory.Delete(true); }
    }

    [Fact]
    public async Task ActualDockerSharesContainerButNotShellStateAndSurvivesSiblingClosure()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("OLLAMACHAT_SHARED_DOCKER_TEST") == "1",
            "Set OLLAMACHAT_SHARED_DOCKER_TEST=1 on a Docker host.");
        var directory = Directory.CreateTempSubdirectory("todot-shared-live-");
        try
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(directory.FullName, (UnixFileMode)511);
            var owner = Guid.NewGuid();
            var otherOwner = Guid.NewGuid();
            var root = ToDotRoutingPolicy.SharedWorkspaceRoot(directory.FullName, owner, create: true);
            var otherRoot = ToDotRoutingPolicy.SharedWorkspaceRoot(directory.FullName, otherOwner, create: true);
            var one = ToDotRoutingPolicy.CreateWorkspace(root);
            var two = ToDotRoutingPolicy.CreateWorkspace(root);
            var three = ToDotRoutingPolicy.CreateWorkspace(otherRoot);
            var profileId = Guid.NewGuid();
            var definition = new DockerSandboxDefinition { Image = "ubuntu:24.04", Network = "none", CommandTimeoutSeconds = 20 };
            var token = TestContext.Current.CancellationToken;
            await using var registry = new SharedDockerSessionRegistry();
            async Task<ISandbox> Open(Guid id, string workspace, string sharedRoot)
            {
                var sandbox = await registry.AcquireAsync(id, definition, new SandboxCreateContext
                {
                    ProfileId = profileId, ProfileName = "Test", SessionId = Guid.NewGuid().ToString("N"), WorkspacePath = workspace
                }, sharedRoot, "test", token);
                try { await sandbox.InitializeAsync(token); return sandbox; }
                catch { await sandbox.DisposeAsync(); throw; }
            }
            async Task<string> Run(ISandbox sandbox, string command)
            {
                var result = await sandbox.ExecuteAsync(command, token);
                Assert.Equal(0, result.ExitCode);
                return result.StandardOutput.Trim();
            }
            await using var first = await Open(owner, one, root);
            await using var second = await Open(owner, two, root);
            await using var isolated = await Open(otherOwner, three, otherRoot);
            var host = await Run(first, "hostname");
            Assert.Equal(host, await Run(second, "hostname"));
            Assert.NotEqual(host, await Run(isolated, "hostname"));
            Assert.Equal(first.ContainerWorkspacePath, await Run(first, "pwd"));
            Assert.Equal(second.ContainerWorkspacePath, await Run(second, "pwd"));
            await Task.WhenAll(Run(first, "mkdir -p a; cd a; export TOPIC=alpha; echo shared > ../proof"),
                Run(second, "mkdir -p b; cd b; export TOPIC=beta"));
            Assert.Equal("alpha", await Run(first, "echo $TOPIC"));
            Assert.Equal("beta", await Run(second, "echo $TOPIC"));
            Assert.EndsWith("/a", await Run(first, "pwd"));
            Assert.EndsWith("/b", await Run(second, "pwd"));
            Assert.Equal("shared", await Run(second, $"cat /workspace/{Path.GetFileName(one)}/proof"));
            Assert.Equal("isolated", await Run(isolated, $"test ! -e /workspace/{Path.GetFileName(one)}/proof && echo isolated"));
            await first.DisposeAsync();
            Assert.Equal(host, await Run(second, "hostname"));
            await using var reopened = await Open(owner, one, root);
            Assert.Equal(host, await Run(reopened, "hostname"));
            Assert.Equal("shared", await Run(reopened, "cat proof"));
            Assert.Equal("", await Run(reopened, "echo ${TOPIC-}"));
            await reopened.DisposeAsync();
            await second.DisposeAsync();
            await using var restored = await Open(owner, one, root);
            Assert.NotEqual(host, await Run(restored, "hostname"));
            Assert.Equal("shared", await Run(restored, "cat proof"));
        }
        finally { directory.Delete(true); }
    }
}
