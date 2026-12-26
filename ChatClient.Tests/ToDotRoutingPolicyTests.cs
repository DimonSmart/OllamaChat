using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services.ToDot;
using ChatClient.Application.Services;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using Moq;

namespace ChatClient.Tests;

public sealed class ToDotRoutingPolicyTests
{
    [Fact]
    public async Task McpSchemaOffersAgentChoiceWithoutHostResourceArguments()
    {
        await using var host = new BuiltInMcpTestHost();
        var client = await host.ConnectAsync(new McpServerSessionBinding { ServerId = ToDotAgentDefinitions.McpServerId });
        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        var tool = Assert.Single(tools, candidate => candidate.Name == "delegate_topic");
        var properties = tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).Order().ToArray();
        Assert.Equal(new[] { "agentId", "recallMemory", "request", "topic" }, properties);
        var required = tool.JsonSchema.GetProperty("required").EnumerateArray().Select(property => property.GetString()).Order().ToArray();
        Assert.Equal(new[] { "request", "topic" }, required);
    }

    [Fact]
    public void TemplateChoiceIsExplicitAndNeverChangesExistingTopic()
    {
        var coder = Guid.NewGuid();
        var policy = new ToDotRoutingSettings { AgentTemplateIds = [coder] };
        Assert.Equal(ToDotAgentDefinitions.TopicId, ToDotRoutingPolicy.ChooseAgent(policy, null));
        Assert.Equal(coder, ToDotRoutingPolicy.ChooseAgent(policy, coder.ToString()));
        Assert.Equal(coder, ToDotRoutingPolicy.ChooseAgent(policy, null, coder.ToString()));
        Assert.Equal("TopicAgentNotAllowed", Assert.Throws<ChatManagementException>(() =>
            ToDotRoutingPolicy.ChooseAgent(policy, Guid.NewGuid().ToString())).Code);
        Assert.Equal("TopicAgentNotAllowed", Assert.Throws<ChatManagementException>(() =>
            ToDotRoutingPolicy.ChooseAgent(policy, ToDotAgentDefinitions.ToDotId.ToString())).Code);
        Assert.Equal("TopicAgentMismatch", Assert.Throws<ChatManagementException>(() =>
            ToDotRoutingPolicy.ChooseAgent(policy, coder.ToString(), ToDotAgentDefinitions.TopicId.ToString())).Code);
        policy.AgentTemplateIds.Clear();
        Assert.Equal("TopicAgentNotAllowed", Assert.Throws<ChatManagementException>(() =>
            ToDotRoutingPolicy.ChooseAgent(policy, null, coder.ToString())).Code);
    }

    [Fact]
    public async Task RequiredResourcesMustBeApprovedAndEachTopicGetsItsOwnWorkspace()
    {
        var root = Directory.CreateTempSubdirectory("todot-policy-");
        try
        {
            var workspace = Guid.NewGuid();
            var sandbox = Guid.NewGuid();
            var resolver = new Mock<IWorkspaceResolver>(MockBehavior.Strict);
            resolver.Setup(x => x.ResolveAsync(new WorkspaceSelection(WorkspaceId: workspace), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ResolvedWorkspace(workspace, root.FullName));
            var descriptor = new AgentDefinitionDescriptor
            {
                Reference = ToDotRoutingPolicy.Reference(Guid.NewGuid()),
                Name = "Coding",
                RuntimeKind = AgentRuntimeKind.LlmAgent,
                LaunchCapabilities = new AgentLaunchCapabilities { SupportsWorkspace = true, SupportsSandboxProfile = true }
            };
            var token = TestContext.Current.CancellationToken;
            var policy = new ToDotRoutingSettings();
            Assert.Equal("TopicLaunchPolicyRequired", (await Assert.ThrowsAsync<ChatManagementException>(() =>
                ToDotRoutingPolicy.PrepareResourcesAsync(policy, descriptor, resolver.Object, token))).Code);
            descriptor = descriptor with { ConfiguredSandboxProfileId = sandbox };
            Assert.Equal("TopicLaunchPolicyRequired", (await Assert.ThrowsAsync<ChatManagementException>(() =>
                ToDotRoutingPolicy.PrepareResourcesAsync(policy, descriptor, resolver.Object, token))).Code);
            Assert.Empty(root.EnumerateFileSystemInfos());
            policy.WorkspaceId = workspace;
            var first = await ToDotRoutingPolicy.PrepareResourcesAsync(policy, descriptor, resolver.Object, token);
            var second = await ToDotRoutingPolicy.PrepareResourcesAsync(policy, descriptor, resolver.Object, token);
            Assert.Equal(sandbox.ToString("D"), first.Sandbox);
            Assert.NotEqual(first.Workspace, second.Workspace);
            var otherSandbox = Guid.NewGuid();
            var otherAgent = descriptor with { Reference = ToDotRoutingPolicy.Reference(Guid.NewGuid()), ConfiguredSandboxProfileId = otherSandbox };
            var other = await ToDotRoutingPolicy.PrepareResourcesAsync(policy, otherAgent, resolver.Object, token);
            Assert.Equal(otherSandbox.ToString("D"), other.Sandbox);
            Assert.NotEqual(first.Workspace, other.Workspace);
            Assert.Equal(root.FullName, Path.GetDirectoryName(first.Workspace));
            Assert.True(Directory.Exists(first.Workspace));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(File.GetUnixFileMode(root.FullName), File.GetUnixFileMode(first.Workspace!));
            Assert.Equal(first, await ToDotRoutingPolicy.PrepareResourcesAsync(policy, descriptor, resolver.Object, token, first.Workspace, sandbox, reuse: true));
            Assert.Equal("TopicLaunchPolicyChanged", (await Assert.ThrowsAsync<ChatManagementException>(() =>
                ToDotRoutingPolicy.PrepareResourcesAsync(policy, descriptor, resolver.Object, token, root.FullName, sandbox, reuse: true))).Code);
            Assert.Equal("TopicLaunchPolicyChanged", (await Assert.ThrowsAsync<ChatManagementException>(() =>
                ToDotRoutingPolicy.PrepareResourcesAsync(policy, descriptor, resolver.Object, token, first.Workspace, Guid.NewGuid(), reuse: true))).Code);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void WorkspaceCannotEscapeApprovedRootEvenThroughSymlink()
    {
        var root = Directory.CreateTempSubdirectory("todot-policy-");
        var outside = Directory.CreateTempSubdirectory("todot-outside-");
        try
        {
            var link = Path.Combine(root.FullName, "todot-" + Guid.NewGuid().ToString("N"));
            Assert.Throws<ChatManagementException>(() => ToDotRoutingPolicy.ValidateExistingWorkspace(root.FullName, outside.FullName));
            try
            { Directory.CreateSymbolicLink(link, outside.FullName); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return; }
            Assert.Equal("TopicWorkspaceUnavailable", Assert.Throws<ChatManagementException>(() =>
                ToDotRoutingPolicy.ValidateExistingWorkspace(root.FullName, link)).Code);
            Directory.Delete(link);
        }
        finally { root.Delete(true); outside.Delete(true); }
    }

    [Fact]
    public void TopicOverlayPreservesConfiguredAgentAndEnablesOnlyTopicTools()
    {
        var source = new AgentTemplateDefinition
        {
            AgentName = "Coding",
            Content = "Inspect files.",
            EnableShell = true,
            DefaultSandboxProfileId = Guid.NewGuid(),
            McpServerBindings = [new McpServerSessionBinding { ServerName = "GitHub" }],
            KnowledgeStoreIds = [Guid.NewGuid()]
        };
        var topic = ToDotRoutingPolicy.WithTopicTools(source);
        Assert.Equal(source.Id, topic.Id);
        Assert.True(topic.EnableShell);
        Assert.Equal(source.DefaultSandboxProfileId, topic.DefaultSandboxProfileId);
        Assert.True(topic.EnableFileMemory);
        Assert.False(source.EnableFileMemory);
        Assert.Single(source.McpServerBindings);
        Assert.Equal(source.KnowledgeStoreIds, topic.KnowledgeStoreIds);
        Assert.Contains("Inspect files.", topic.Content);
        Assert.Contains("only flat file names", topic.Content);
        Assert.Contains(topic.McpServerBindings, binding => binding.SelectedTools.Contains("ask_user"));
        var route = Assert.Single(topic.McpServerBindings, b => b.IsToDotServer);
        Assert.False(route.SelectAllTools);
        Assert.Equal(new[] { "describe_topic", ToDotAgentDefinitions.ReportTool }, route.SelectedTools);
        Assert.Contains(topic.McpServerBindings, b => b.ServerName == "GitHub");
    }
}
