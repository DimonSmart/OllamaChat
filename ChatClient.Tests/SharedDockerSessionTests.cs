using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services.Sandbox;
using ChatClient.Api.Services.ToDot;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Domain.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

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
            var profile = new SandboxProfile
            {
                Name = "Shared test",
                ProviderType = "docker",
                AutoApproveShellCommands = true,
                Configuration = "image: ubuntu:24.04\nnetwork: none\ncommandTimeoutSeconds: 20"
            };
            var settings = new UserSettings
            {
                WorkspacesRoot = directory.FullName,
                ToDotRouting = new ToDotRoutingSettings { SharedSandboxProfileId = profile.Id }
            };
            var profiles = new Mock<ISandboxProfileService>();
            profiles.Setup(p => p.GetByIdAsync(profile.Id)).ReturnsAsync(profile);
            var userSettings = new Mock<IUserSettingsService>();
            userSettings.Setup(p => p.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(settings);
            var token = TestContext.Current.CancellationToken;
            await using var registry = new SharedDockerSessionRegistry();
            var provider = new DockerSandboxProvider(NullLogger<DockerSandboxProvider>.Instance);
            var factory = new SandboxSessionFactory(profiles.Object, new SandboxProviderRegistry([provider]),
                NullLogger<SandboxSessionFactory>.Instance, registry, userSettings.Object);
            var execution = new ToDotExecutionSettings(directory.FullName, profile.Id, []);
            // Defaults may change while this ToDot lives; its owned profile and path remain stable.
            settings.WorkspacesRoot = Path.Combine(directory.FullName, "different-default");
            settings.ToDotRouting.SharedSandboxProfileId = Guid.NewGuid();
            Task<SandboxSessionHandle> Open(Guid id, string workspace) => factory.StartSharedAsync(profile.Id, workspace,
                Guid.NewGuid().ToString("N"), id, execution, token);
            await Assert.ThrowsAsync<ChatManagementException>(() => Open(otherOwner, one));
            async Task<string> Run(ISandbox sandbox, string command)
            {
                var result = await sandbox.ExecuteAsync(command, token);
                Assert.Equal(0, result.ExitCode);
                return result.StandardOutput.Trim();
            }
            await using var firstHandle = await Open(owner, one);
            await using var secondHandle = await Open(owner, two);
            Assert.False(firstHandle.AutoApproveShellCommands);
            Assert.False(secondHandle.AutoApproveShellCommands);
            settings.ToDotRouting.SharedSandboxAutoApprove = true;
            await using var isolatedHandle = await Open(otherOwner, three);
            Assert.True(isolatedHandle.AutoApproveShellCommands);
            var first = firstHandle.Instance;
            var second = secondHandle.Instance;
            var isolated = isolatedHandle.Instance;
            var host = await Run(first, "hostname");
            Assert.Equal(host, await Run(second, "hostname"));
            Assert.NotEqual(host, await Run(isolated, "hostname"));
            Assert.Equal(first.ContainerWorkspacePath, await Run(first, "pwd"));
            Assert.Equal(second.ContainerWorkspacePath, await Run(second, "pwd"));
            Assert.Equal(root, first.WorkspaceRootPath);
            Assert.Equal(root, second.WorkspaceRootPath);
            Assert.Equal("/workspace", first.ContainerWorkspaceRootPath);
            Assert.Equal(first.ContainerWorkspacePath, await Run(first, "echo $OLLAMACHAT_WORKING_DIRECTORY"));
            Assert.Equal("/workspace", await Run(second, "echo $OLLAMACHAT_WORKSPACE_ROOT"));
            var filesA = new SessionWorkspaceAgentFileStore(one, sharedRoot: first.WorkspaceRootPath);
            var filesB = new SessionWorkspaceAgentFileStore(two, sharedRoot: second.WorkspaceRootPath);
            var prompt = HarnessRuntimeAgentBuilder.ToDotWorkspaceInstructions(new AgentSessionRuntimeResources
            {
                IsToDotTopic = true,
                WorkspacePath = one,
                Sandbox = first
            }, filesA);
            Assert.Contains(first.ContainerWorkspacePath, prompt);
            Assert.Contains("@workspace", prompt);
            await filesA.WriteAsync("native.txt", "file access", token);
            Assert.Equal("file access", (await Run(first, "cat native.txt")).TrimStart('\uFEFF'));
            Assert.Equal("file access", (await Run(second, $"cat /workspace/{Path.GetFileName(one)}/native.txt")).TrimStart('\uFEFF'));
            Assert.Null(await filesB.ReadAsync("native.txt", token));
            Assert.Equal("file access", await filesB.ReadAsync($"@workspace/{Path.GetFileName(one)}/native.txt", token));
            await Run(second, "echo shell > from-shell.txt");
            Assert.Equal("shell", (await filesB.ReadAsync("from-shell.txt", token))?.Trim());
            Assert.Equal("shell", (await filesA.ReadAsync($"@workspace/{Path.GetFileName(two)}/from-shell.txt", token))?.Trim());
            await Task.WhenAll(Run(first, "mkdir -p a; cd a; export TOPIC=alpha; echo shared > ../proof"),
                Run(second, "mkdir -p b; cd b; export TOPIC=beta"));
            Assert.Equal("alpha", await Run(first, "echo $TOPIC"));
            Assert.Equal("beta", await Run(second, "echo $TOPIC"));
            Assert.EndsWith("/a", await Run(first, "pwd"));
            Assert.EndsWith("/b", await Run(second, "pwd"));
            Assert.Equal("shared", await Run(second, $"cat /workspace/{Path.GetFileName(one)}/proof"));
            Assert.Equal("isolated", await Run(isolated, $"test ! -e /workspace/{Path.GetFileName(one)}/proof && echo isolated"));
            using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cancellation.CancelAfter(TimeSpan.FromMilliseconds(250));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.ExecuteAsync("sleep 2", cancellation.Token));
            }
            await Task.WhenAll(firstHandle.DisposeAsync().AsTask(), Run(second, "echo still-running"));
            Assert.Equal(host, await Run(second, "hostname"));
            await using var reopenedHandle = await Open(owner, one);
            var reopened = reopenedHandle.Instance;
            Assert.Equal(host, await Run(reopened, "hostname"));
            Assert.Equal("shared", await Run(reopened, "cat proof"));
            Assert.Equal("", await Run(reopened, "echo ${TOPIC-}"));
            await reopenedHandle.DisposeAsync();
            await secondHandle.DisposeAsync();
            await using var restoredHandle = await Open(owner, one);
            var restored = restoredHandle.Instance;
            Assert.NotEqual(host, await Run(restored, "hostname"));
            Assert.Equal("shared", await Run(restored, "cat proof"));
        }
        finally { directory.Delete(true); }
    }
}
