using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;
using Microsoft.Extensions.AI;

namespace ChatClient.Tests;

public class AgentTemplateBuilderTests
{
    [Fact]
    public void FileMemory_DefaultsToDisabled_AndIsRetainedByCloneAndExecutionSpec()
    {
        var template = new AgentTemplateDefinition { EnableFileMemory = true };

        Assert.True(template.Clone().EnableFileMemory);
        Assert.True(AgentExecutionSpecFactory.FromTemplate(template).EnableFileMemory);
        Assert.False(new AgentTemplateDefinition().EnableFileMemory);
    }

    [Fact]
    public void NewAgent_BuildsDefinitionWithBindings()
    {
        var serverId = Guid.NewGuid();

        var definition = AgentTemplateBuilder
            .New("Character Reader", "character-reader")
            .WithSummary("Reads the current cursor position and updates the registry.")
            .WithAvatarText("CR")
            .WithInstructions("Read the cursor and update the registry.")
            .WithDefaultModel(serverId, "model-a")
            .WithTemperature(0.2)
            .WithRepeatPenalty(1.1)
            .WithBinding("character-registry", binding => binding
                .DisplayAs("Registry")
                .OnlyTools("read_registry", "save_registry")
                .WithRoots(@"C:\books")
                .WithParameter("registryId", "characters"))
            .Build();

        Assert.Equal("Character Reader", definition.AgentName);
        Assert.Equal("character-reader", definition.ShortName);
        Assert.Equal("Reads the current cursor position and updates the registry.", definition.Summary);
        Assert.Equal("CR", definition.AvatarText);
        Assert.Equal("Read the cursor and update the registry.", definition.Content);
        Assert.Equal(serverId, definition.LlmId);
        Assert.Equal("model-a", definition.ModelName);
        Assert.Equal(0.2, definition.Temperature);
        Assert.Equal(1.1, definition.RepeatPenalty);
        var binding = Assert.Single(definition.McpServerBindings);
        Assert.Equal("character-registry", binding.ServerName);
        Assert.Equal("Registry", binding.DisplayName);
        Assert.False(binding.SelectAllTools);
        Assert.Equal(["read_registry", "save_registry"], binding.SelectedTools);
        Assert.Equal([@"C:\books"], binding.Roots);
        Assert.Equal("characters", binding.Parameters["registryId"]);
    }

    [Fact]
    public void FromExistingAgent_CanOverrideDefinitionAndBuildRunRequest()
    {
        var saved = new AgentTemplateDefinition
        {
            Id = Guid.NewGuid(),
            AgentName = "Knowledge Reader",
            Summary = "Reads from the knowledge base.",
            ShortName = "knowledge-reader",
            Content = "Read the knowledge base.",
            ModelName = "model-old",
            LlmId = Guid.NewGuid(),
            McpServerBindings =
            [
                new McpServerSessionBinding
                {
                    BindingId = Guid.NewGuid(),
                    ServerName = "knowledge-book",
                    Enabled = true,
                    SelectAllTools = true
                }
            ]
        };
        var resolvedModel = new ServerModel(Guid.NewGuid(), "model-new");

        var request = AgentTemplateBuilder
            .From(saved)
            .WithInstructions("Read only chapter 1 and return structured notes.")
            .WithBinding("knowledge-book", binding => binding
                .OnlyTools("kb_search")
                .WithParameter("sourceFile", @"C:\docs\book.md"))
            .Build()
            .ForRun()
            .UsingModel(resolvedModel)
            .WithFunctions("mock-web:search")
            .AddMessage(ChatRole.System, "Existing conversation")
            .WithUserMessage("Scan chapter 1")
            .Build();

        Assert.Equal("Knowledge Reader", request.Agent.AgentName);
        Assert.Equal("Reads from the knowledge base.", request.Agent.Summary);
        Assert.Equal("Read only chapter 1 and return structured notes.", request.Agent.Content);
        Assert.Equal(resolvedModel.ServerId, request.Agent.LlmId);
        Assert.Equal(resolvedModel.ModelName, request.Agent.ModelName);
        Assert.Equal(resolvedModel.ServerId, request.ResolvedModel.ServerId);
        Assert.Equal(resolvedModel.ModelName, request.Configuration.ModelName);
        Assert.Equal(["mock-web:search"], request.Configuration.Functions);
        Assert.Single(request.Conversation);
        Assert.Equal(ChatRole.System, request.Conversation[0].Role);
        Assert.Equal("Existing conversation", request.Conversation[0].Text);
        Assert.Equal("Scan chapter 1", request.UserMessage);

        var binding = Assert.Single(request.Agent.McpServerBindings);
        Assert.Equal("knowledge-book", binding.ServerName);
        Assert.False(binding.SelectAllTools);
        Assert.Equal(["kb_search"], binding.SelectedTools);
        Assert.Equal(@"C:\docs\book.md", binding.Parameters["sourceFile"]);
    }

    [Fact]
    public void ForRun_PreservesNativeConversationAttributionThroughProviderBoundary()
    {
        var original = new ChatMessage(ChatRole.Assistant, "  review  ")
        {
            AuthorName = "Reviewer A",
            MessageId = "review-1",
            AdditionalProperties = new() { ["executorId"] = "reviewer-a" }
        };
        var request = AgentTemplateBuilder.New("Writer", "writer").Build().ForRun()
            .UsingModel(new ServerModel(Guid.NewGuid(), "model"))
            .WithConversation([original]).Build();
        var actual = Assert.Single(ChatClient.Api.Client.Services.Agentic.HttpAgenticExecutionRuntime.BuildChatMessages(request));
        Assert.Equal("review", actual.Text);
        Assert.Equal("Reviewer A", actual.AuthorName);
        Assert.Equal("review-1", actual.MessageId);
        Assert.Equal("reviewer-a", actual.AdditionalProperties!["executorId"]);
        Assert.NotSame(original, actual);
        Assert.Equal("  review  ", original.Text);
    }

    [Fact]
    public void ForRun_CanUseDefinitionDefaultModel()
    {
        var serverId = Guid.NewGuid();
        var definition = AgentTemplateBuilder
            .New("Planner", "planner")
            .WithDefaultModel(serverId, "model-a")
            .Build();

        var request = definition
            .ForRun()
            .UsingDefaultModel()
            .WithUserMessage("Plan the task.")
            .Build();

        Assert.Equal(serverId, request.ResolvedModel.ServerId);
        Assert.Equal("model-a", request.ResolvedModel.ModelName);
        Assert.Equal("model-a", request.Configuration.ModelName);
        Assert.Equal("Plan the task.", request.UserMessage);
    }

    [Fact]
    public void AgentId_DefaultsToStableGuidAndIgnoresDisplayAliasChanges()
    {
        var agentId = Guid.NewGuid();
        var definition = new AgentExecutionSpec
        {
            Id = agentId,
            AgentName = "Researcher",
            ShortName = "researcher"
        };

        Assert.Equal(agentId.ToString("N"), definition.AgentId);

        definition.ShortName = "reviewer";

        Assert.Equal(agentId.ToString("N"), definition.AgentId);
    }

    [Fact]
    public void AgentId_UsesRuntimeAgentIdWhenProvided()
    {
        var description = new AgentTemplateDefinition
        {
            Id = Guid.NewGuid(),
            AgentName = "Workflow Host",
            RuntimeAgentId = "host"
        };

        Assert.Equal("host", description.AgentId);
    }

    [Fact]
    public void CloneAndExecutionMapping_PreserveBackgroundAgentIds()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var template = new AgentTemplateDefinition
        {
            AgentName = "Coordinator",
            BackgroundAgentIds = [first, second]
        };

        var clone = template.Clone();
        var execution = AgentExecutionSpecFactory.FromTemplate(template);

        Assert.Equal([first, second], clone.BackgroundAgentIds);
        Assert.Equal([first, second], execution.BackgroundAgentIds);
        Assert.NotSame(template.BackgroundAgentIds, clone.BackgroundAgentIds);
    }
    [Fact]
    public void CloneAndExecutionMapping_PreserveAvatarAndDeepCopyMutableCollections()
    {
        var template = new AgentTemplateDefinition
        {
            AgentName = "Factory worker",
            AvatarText = "WK",
            RuntimeAgentId = "worker",
            BackgroundAgentIds = [Guid.NewGuid()],
            KnowledgeStoreIds = [Guid.NewGuid()],
            McpServerBindings = [new McpServerSessionBinding
            {
                ServerName = "tools",
                SelectedTools = ["search"],
                Roots = ["/workspace"],
                Parameters = new() { ["limit"] = "10" }
            }]
        };
        var clone = template.Clone();
        var execution = AgentExecutionSpecFactory.FromTemplate(template);
        var executionCopy = execution.Clone();
        Assert.Equal("WK", clone.AvatarText);
        Assert.Equal("WK", execution.AvatarText);
        Assert.Equal("worker", executionCopy.RuntimeAgentId);
        var expected = System.Text.Json.JsonSerializer.Serialize<AgentModelBase>(template);
        Assert.Equal(expected, System.Text.Json.JsonSerializer.Serialize<AgentModelBase>(clone));
        Assert.Equal(expected, System.Text.Json.JsonSerializer.Serialize<AgentModelBase>(execution));
        Assert.Equal(expected, System.Text.Json.JsonSerializer.Serialize<AgentModelBase>(executionCopy));
        clone.BackgroundAgentIds.Clear();
        execution.KnowledgeStoreIds.Clear();
        executionCopy.McpServerBindings[0].Parameters["limit"] = "99";
        executionCopy.McpServerBindings[0].Roots.Clear();
        Assert.Single(template.BackgroundAgentIds);
        Assert.Single(template.KnowledgeStoreIds);
        Assert.Equal("10", template.McpServerBindings[0].Parameters["limit"]);
        Assert.Single(template.McpServerBindings[0].Roots);
        Assert.Equal("10", execution.McpServerBindings[0].Parameters["limit"]);
    }

}
