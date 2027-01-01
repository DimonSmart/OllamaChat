using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services.ToDot;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;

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
        var cancel = Assert.Single(tools, candidate => candidate.Name == ToDotAgentDefinitions.CancelTaskTool);
        Assert.Equal(new[] { "taskId" }, cancel.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(new[] { "taskId" }, cancel.JsonSchema.GetProperty("required").EnumerateArray().Select(property => property.GetString()).ToArray());
    }

    [Fact]
    public void TemplateChoiceIsExplicitAndNeverChangesExistingTopic()
    {
        var coder = Guid.NewGuid();
        var policy = new ToDotExecutionSettings("", null, [coder]);
        Assert.Equal(ToDotAgentDefinitions.TopicId, ToDotRoutingPolicy.ChooseAgent(policy, null));
        Assert.Equal(coder, ToDotRoutingPolicy.ChooseAgent(policy, coder.ToString()));
        Assert.Equal(coder, ToDotRoutingPolicy.ChooseAgent(policy, null, coder.ToString()));
        Assert.Equal("TopicAgentNotAllowed", Assert.Throws<ChatManagementException>(() =>
            ToDotRoutingPolicy.ChooseAgent(policy, Guid.NewGuid().ToString())).Code);
        Assert.Equal("TopicAgentNotAllowed", Assert.Throws<ChatManagementException>(() =>
            ToDotRoutingPolicy.ChooseAgent(policy, ToDotAgentDefinitions.ToDotId.ToString())).Code);
        Assert.Equal("TopicAgentMismatch", Assert.Throws<ChatManagementException>(() =>
            ToDotRoutingPolicy.ChooseAgent(policy, coder.ToString(), ToDotAgentDefinitions.TopicId.ToString())).Code);
        policy = policy with { AgentTemplateIds = [] };
        Assert.Equal("TopicAgentNotAllowed", Assert.Throws<ChatManagementException>(() =>
            ToDotRoutingPolicy.ChooseAgent(policy, null, coder.ToString())).Code);
    }

    [Fact]
    public void WorkspaceAndDockerComeFromTheToDotNotTheSpecialist()
    {
        var root = Directory.CreateTempSubdirectory("todot-policy-");
        try
        {
            var owner = Guid.NewGuid();
            var sandbox = Guid.NewGuid();
            var descriptor = new AgentDefinitionDescriptor
            {
                Reference = ToDotRoutingPolicy.Reference(Guid.NewGuid()),
                Name = "Coding",
                RuntimeKind = AgentRuntimeKind.LlmAgent,
                LaunchCapabilities = new AgentLaunchCapabilities { SupportsWorkspace = true, SupportsSandboxProfile = true },
                ConfiguredSandboxProfileId = Guid.NewGuid()
            };
            var policy = new ToDotExecutionSettings(root.FullName, null, []);
            Assert.Equal("TopicLaunchPolicyRequired", Assert.Throws<ChatManagementException>(() =>
                ToDotRoutingPolicy.PrepareResources(policy, descriptor, toDotId: owner)).Code);
            Assert.Empty(root.EnumerateFileSystemInfos());
            policy = policy with { SharedSandboxProfileId = sandbox };
            var first = ToDotRoutingPolicy.PrepareResources(policy, descriptor, toDotId: owner);
            var second = ToDotRoutingPolicy.PrepareResources(policy, descriptor with { ConfiguredSandboxProfileId = Guid.NewGuid() }, toDotId: owner);
            Assert.Equal(sandbox.ToString("D"), first.Sandbox);
            Assert.Equal(first.Sandbox, second.Sandbox);
            Assert.NotEqual(first.Workspace, second.Workspace);
            var expectedRoot = Path.Combine(root.FullName, "todot-root-" + owner.ToString("N"));
            Assert.Equal(expectedRoot, Path.GetDirectoryName(first.Workspace));
            Assert.Equal(expectedRoot, Path.GetDirectoryName(second.Workspace));
            Assert.True(Directory.Exists(Path.Combine(expectedRoot, "shared")));
            Assert.True(Directory.Exists(first.Workspace));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(File.GetUnixFileMode(expectedRoot), File.GetUnixFileMode(first.Workspace!));
            Assert.Equal(first, ToDotRoutingPolicy.PrepareResources(policy, descriptor, first.Workspace, sandbox, reuse: true, toDotId: owner));
            Assert.Equal("TopicLaunchPolicyChanged", Assert.Throws<ChatManagementException>(() =>
                ToDotRoutingPolicy.PrepareResources(policy, descriptor, root.FullName, sandbox, reuse: true, toDotId: owner)).Code);
            Assert.Equal("TopicLaunchPolicyChanged", Assert.Throws<ChatManagementException>(() =>
                ToDotRoutingPolicy.PrepareResources(policy, descriptor, first.Workspace, Guid.NewGuid(), reuse: true, toDotId: owner)).Code);
            var other = ToDotRoutingPolicy.PrepareResources(policy, descriptor, toDotId: Guid.NewGuid());
            Assert.NotEqual(expectedRoot, Path.GetDirectoryName(other.Workspace));
            var filesOnly = descriptor with { LaunchCapabilities = new AgentLaunchCapabilities { SupportsWorkspace = true }, ConfiguredSandboxProfileId = null };
            var fileTopic = ToDotRoutingPolicy.PrepareResources(policy with { SharedSandboxProfileId = null }, filesOnly, toDotId: owner);
            Assert.Null(fileTopic.Sandbox);
            Assert.Equal(expectedRoot, Path.GetDirectoryName(fileTopic.Workspace));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void ToDotExecutionSnapshotIsIndependentFromGlobalDefaultsAndOtherInstances()
    {
        var specialist = Guid.NewGuid();
        var other = Guid.NewGuid();
        var global = new UserSettings
        {
            WorkspacesRoot = "/original", ToDotRouting = new ToDotRoutingSettings
            {
                AgentTemplateIds = [specialist], SharedSandboxProfileId = Guid.NewGuid()
            }
        };
        var first = ToDotExecutionSettings.FromDefaults(global);
        global.ToDotRouting.AgentTemplateIds = [other];
        global.ToDotRouting.SharedSandboxProfileId = Guid.NewGuid();
        global.WorkspacesRoot = "/new-default";
        var second = ToDotExecutionSettings.FromDefaults(global);
        Assert.True(first.Allows(specialist));
        Assert.False(first.Allows(other));
        Assert.True(second.Allows(other));
        Assert.NotEqual(first.SharedSandboxProfileId, second.SharedSandboxProfileId);
        Assert.Equal("/original", first.WorkspacesRoot);
        Assert.True(ToDotExecutionSettings.Equivalent(first, first.Snapshot()));
        Assert.False(ToDotExecutionSettings.Equivalent(first, second));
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
    public void OldStockCoordinatorPromptUpgradesOnlyInRuntimeAndPreservesSnapshotIdentity()
    {
        var old = new AgentTemplateDefinition
        {
            Id = ToDotAgentDefinitions.ToDotId,
            Content = ToDotRoutingPolicy.LegacyCoordinatorInstructions.ReplaceLineEndings("\r\n"),
            UpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var runtime = ToDotRoutingPolicy.WithCoordinatorInstructions(old);
        Assert.Equal(old.Id, runtime.Id);
        Assert.Equal(old.UpdatedAt, runtime.UpdatedAt);
        Assert.Contains("Cedar", old.Content);
        Assert.DoesNotContain("Cedar", runtime.Content);
        old.Content += "\nMy custom routing rule.";
        Assert.Same(old, ToDotRoutingPolicy.WithCoordinatorInstructions(old));
    }

    [Fact]
    public void StockRootGainsTaskCancellationWithoutChangingExplicitRestrictedBindings()
    {
        var stock = new AgentTemplateDefinition
        {
            Id = ToDotAgentDefinitions.ToDotId,
            Content = ToDotRoutingPolicy.PreviousCoordinatorInstructions,
            McpServerBindings = [new McpServerSessionBinding
            {
                ServerId = ToDotAgentDefinitions.McpServerId,
                Enabled = true,
                SelectAllTools = false,
                SelectedTools = ["list_topics", "delegate_topic", "answer_direct", "list_todot_tasks"]
            }]
        };
        var runtime = ToDotRoutingPolicy.WithCoordinatorInstructions(stock);
        Assert.Contains(ToDotAgentDefinitions.CancelTaskTool, runtime.Content);
        Assert.Contains(ToDotAgentDefinitions.CancelTaskTool, Assert.Single(runtime.McpServerBindings).SelectedTools);
        Assert.DoesNotContain(ToDotAgentDefinitions.CancelTaskTool, Assert.Single(stock.McpServerBindings).SelectedTools);
        ToDotRoutingPolicy.UpgradeStockRoutingBindings(runtime.McpServerBindings);
        Assert.Single(runtime.McpServerBindings[0].SelectedTools, t => t == ToDotAgentDefinitions.CancelTaskTool);
        stock.McpServerBindings[0].SelectedTools = ["list_topics"];
        var restricted = ToDotRoutingPolicy.WithCoordinatorInstructions(stock);
        Assert.DoesNotContain(ToDotAgentDefinitions.CancelTaskTool, restricted.McpServerBindings[0].SelectedTools);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GenericTopicCannotWriteGlobalProfileButSpecializedTemplateRetainsExplicitBindings(bool selectAll)
    {
        var profile = new McpServerSessionBinding
        {
            ServerId = ChatClient.Api.Services.BuiltIn.BuiltInUserProfileMcpServerTools.Descriptor.Id,
            SelectAllTools = selectAll,
            SelectedTools = ["profile_get_all", "profile_set"]
        };
        var source = new AgentTemplateDefinition { Id = ToDotAgentDefinitions.TopicId, McpServerBindings = [profile] };
        var generic = ToDotRoutingPolicy.WithTopicTools(source);
        var binding = Assert.Single(generic.McpServerBindings, b => b.Matches(ChatClient.Api.Services.BuiltIn.BuiltInUserProfileMcpServerTools.Descriptor));
        Assert.False(binding.SelectAllTools);
        Assert.Contains("profile_get_all", binding.SelectedTools);
        Assert.DoesNotContain("profile_set", binding.SelectedTools);
        Assert.Contains("profile_set", profile.SelectedTools);
        source.Id = Guid.NewGuid();
        var specialist = ToDotRoutingPolicy.WithTopicTools(source);
        var specialistBinding = Assert.Single(specialist.McpServerBindings, b => b.Matches(ChatClient.Api.Services.BuiltIn.BuiltInUserProfileMcpServerTools.Descriptor));
        Assert.Equal(selectAll, specialistBinding.SelectAllTools);
        Assert.Contains("profile_set", specialistBinding.SelectedTools);
    }

    [Fact]
    public void MinimalStockTopicRetainsBlockingQuestionsWithoutUnrelatedTools()
    {
        var source = new AgentTemplateDefinition
        {
            Id = ToDotAgentDefinitions.TopicId,
            Content = ToDotRoutingPolicy.MinimalTopicInstructions,
            EnableFileMemory = true,
            McpServerBindings = [new McpServerSessionBinding
            {
                ServerId = ToDotAgentDefinitions.McpServerId,
                SelectAllTools = false,
                SelectedTools = ["describe_topic"]
            }]
        };
        var topic = ToDotRoutingPolicy.WithTopicTools(source);
        Assert.True(topic.EnableFileMemory);
        Assert.Contains(source.Content, topic.Content);
        Assert.Contains("ask_user", topic.Content);
        Assert.Equal(2, topic.McpServerBindings.Count);
        Assert.Equal(new[] { "ask_user", "describe_topic" }, topic.McpServerBindings.SelectMany(b => b.SelectedTools).Order().ToArray());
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
