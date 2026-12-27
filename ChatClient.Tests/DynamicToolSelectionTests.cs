using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;
using DimonSmart.LocalVectorSearch.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Embeddings;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Runtime.CompilerServices;
using System.Text.Json;

#pragma warning disable MAAI001

namespace ChatClient.Tests;

public sealed class DynamicToolSelectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void TemplateOptInSurvivesCloningAndSerialization()
    {
        Assert.False(new AgentTemplateDefinition().EnableDynamicToolSelection);
        var template = new AgentTemplateDefinition { EnableDynamicToolSelection = true };
        Assert.True(template.Clone().EnableDynamicToolSelection);
        Assert.True(AgentExecutionSpecFactory.FromTemplate(template).EnableDynamicToolSelection);
        Assert.True(JsonSerializer.Deserialize<AgentTemplateDefinition>(JsonSerializer.Serialize(template))!.EnableDynamicToolSelection);
    }

    [Fact]
    public async Task IndexUsesOnlyPurposeTextAndExactNamesStaySearchable()
    {
        var toolSet = CreateCatalog();
        var embedding = new RecordingEmbedding();
        using var selector = new DynamicToolSelector(DynamicToolContextProvider.Candidates(toolSet), () => embedding, NullLogger.Instance);
        var selected = await selector.SelectAsync("hidden_target", 1, Ct);
        Assert.Equal("hidden_target", Assert.Single(selected).RegisteredName);
        await selector.SelectAsync("initial question", 6, Ct);
        Assert.Equal(new[] { "General purpose", "Read the requested source file" }, embedding.Documents.Order().ToArray());
        Assert.DoesNotContain(embedding.Documents, text => text.Contains("properties", StringComparison.Ordinal) || text.Contains("private-root", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnavailableEmbeddingsStillFindExactAuthorizedTool()
    {
        using var selector = new DynamicToolSelector(DynamicToolContextProvider.Candidates(CreateCatalog()),
            () => throw new InvalidOperationException("offline"), NullLogger.Instance);
        Assert.Equal("hidden_target", Assert.Single(await selector.SelectAsync("hidden_target", 1, Ct)).RegisteredName);
        Assert.Empty(await selector.SelectAsync("nonexistent_private_tool", 4, Ct));
    }

    [Fact]
    public async Task HarnessLoadsOriginalTypedFunctionAndResetsBetweenRuns()
    {
        int invoked = 0;
        var toolSet = CreateCatalog(() => invoked++);
        using var selector = new DynamicToolSelector(DynamicToolContextProvider.Candidates(toolSet), () => new RecordingEmbedding(), NullLogger.Instance);
        var options = new HarnessAgentOptions
        {
            Name = "Tool selection test",
            ChatOptions = new ChatOptions { Tools = toolSet.Tools.ToList(), ToolMode = ChatToolMode.Auto },
            DisableTodoProvider = true, DisableAgentModeProvider = true, DisableFileMemory = true, DisableWebSearch = true,
            DisableAgentSkillsProvider = true, DisableOpenTelemetry = true, DisableCompaction = true
        };
        new DynamicToolContextProvider(selector, DynamicToolContextProvider.Candidates(toolSet)).Configure(options);
        using var client = new ScriptedClient(toolSet.MetadataByName["hidden_target"].Tool);
        var agent = client.AsHarnessAgent(options);
        var session = await agent.CreateSessionAsync(Ct);
        await foreach (var _ in agent.RunStreamingAsync([new ChatMessage(ChatRole.User, "initial question")], session, cancellationToken: Ct)) { }
        Assert.Equal(1, invoked);
        await foreach (var _ in agent.RunStreamingAsync([new ChatMessage(ChatRole.User, "another initial question")], session, cancellationToken: Ct)) { }
        Assert.Equal(1, invoked);
        Assert.Equal(4, client.Steps);
    }

    private static AgenticToolSet CreateCatalog(Action? invoked = null)
    {
        using var json = JsonDocument.Parse("""{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}""");
        AppToolDescriptor Make(string name, string purpose, bool builtIn = false) => new(
            "server:" + name, "server", name, name, purpose + " Binding context: private-root.", json.RootElement.Clone(),
            null, false, true, false, true, false, (args, _) =>
            {
                if (name == "hidden_target")
                {
                    Assert.Equal("README.md", args["path"]?.ToString());
                    invoked?.Invoke();
                }
                return Task.FromResult<object>("result");
            }, PurposeDescription: purpose, IsBuiltIn: builtIn);
        var descriptors = Enumerable.Range(0, 7).Select(i => Make($"general_{i}", "General purpose"))
            .Append(Make("hidden_target", "Read the requested source file"))
            .Append(Make("ask_user", "Ask a question", true))
            .Append(Make("nonexistent_private_tool", "Unknown privilege")).ToArray();
        return AgenticToolSetBuilder.Build(descriptors.Where(d => d.ToolName != "nonexistent_private_tool").Select(d => d.QualifiedName).ToArray(),
            descriptors, new AgenticToolInvocationPolicyOptions(), Mock.Of<IMcpUserInteractionService>(), NullLogger.Instance);
    }

    private sealed class RecordingEmbedding : IEmbeddingProvider
    {
        public List<string> Documents { get; } = [];

        public Task<IReadOnlyList<EmbeddingVector>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            Documents.AddRange(texts);
            return Task.FromResult<IReadOnlyList<EmbeddingVector>>(texts.Select(t =>
                new EmbeddingVector(t == "General purpose" ? [1f, 0f] : [0f, 1f])).ToArray());
        }

        public Task<EmbeddingVector> EmbedQueryAsync(string text, CancellationToken cancellationToken) =>
            Task.FromResult(new EmbeddingVector([1f, 0f]));
    }

    private sealed class ScriptedClient(AITool original) : IChatClient
    {
        public int Steps { get; private set; }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata)
            ? new ChatClientMetadata("fixture", null, "scripted") : null;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Steps++;
            var tools = options?.Tools ?? [];
            Assert.Contains(tools, t => t.Name == "ask_user");
            Assert.DoesNotContain(tools, t => t.Name == "nonexistent_private_tool");
            if (Steps is 1 or 4)
            {
                Assert.DoesNotContain(tools, t => t.Name == "hidden_target");
                Assert.Equal(6, tools.Count(t => t.Name.StartsWith("general_", StringComparison.Ordinal)));
            }
            if (Steps == 1)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("search", "tool_search",
                    new Dictionary<string, object?> { ["query"] = "hidden_target" })]) { FinishReason = ChatFinishReason.ToolCalls };
            }
            else if (Steps == 2)
            {
                var function = Assert.IsAssignableFrom<AIFunction>(Assert.Single(tools, t => t.Name == "hidden_target"));
                Assert.Same(original, function);
                Assert.True(function.JsonSchema.GetProperty("properties").TryGetProperty("path", out _));
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("execute", "hidden_target",
                    new Dictionary<string, object?> { ["path"] = "README.md" })]) { FinishReason = ChatFinishReason.ToolCalls };
            }
            else
            {
                if (Steps == 3)
                    Assert.Contains(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>(), result => result.CallId == "execute");
                yield return new ChatResponseUpdate(ChatRole.Assistant, "done") { FinishReason = ChatFinishReason.Stop };
            }
            await Task.CompletedTask;
        }

        public void Dispose() { }
    }
}
