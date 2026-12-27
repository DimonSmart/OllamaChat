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
using OpenAI;
using System.ClientModel;
using System.Text;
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
        var template = new AgentTemplateDefinition { EnableDynamicToolSelection = true, DynamicToolEmbeddingModel = "bge-m3" };
        Assert.True(template.Clone().EnableDynamicToolSelection);
        Assert.Equal("bge-m3", template.Clone().DynamicToolEmbeddingModel);
        Assert.Equal("bge-m3", AgentExecutionSpecFactory.FromTemplate(template).DynamicToolEmbeddingModel);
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
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableWebSearch = true,
            DisableAgentSkillsProvider = true,
            DisableOpenTelemetry = true,
            DisableCompaction = true
        };
        new DynamicToolContextProvider(selector, DynamicToolContextProvider.Candidates(toolSet)).Configure(options);
        using var client = new ScriptedClient();
        var agent = client.AsHarnessAgent(options);
        var session = await agent.CreateSessionAsync(Ct);
        await foreach (var _ in agent.RunStreamingAsync([new ChatMessage(ChatRole.User, "initial question")], session, cancellationToken: Ct))
        { }
        Assert.Equal(1, invoked);
        await foreach (var _ in agent.RunStreamingAsync([new ChatMessage(ChatRole.User, "another initial question")], session, cancellationToken: Ct))
        { }
        Assert.Equal(1, invoked);
        Assert.Equal(4, client.Steps);
    }

    // Optional real-catalog regression: no live mutations, no LLM, real local embeddings.
    [Fact]
    public async Task RealCatalogRetrieval()
    {
        var path = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_CATALOG_TEST_FILE");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(path), "Set OLLAMACHAT_TOOL_CATALOG_TEST_FILE to opt in.");
        var catalog = JsonSerializer.Deserialize<CatalogEntry[]>(await File.ReadAllTextAsync(path!, Ct),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var descriptors = catalog.Select(entry => new AgenticRegisteredTool(
            entry.Name, entry.Server, entry.Name, "mcp", null, false,
            AIFunctionFactory.Create(() => "not executed", entry.Name, entry.Description), entry.Description, false)).ToArray();
        var embeddingModel = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_CATALOG_EMBEDDING_MODEL") ?? EmbeddedModels.DefaultName;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        using var provider = EmbeddedEmbeddingProvider.Create(embeddingModel,
            cacheDirectory: Environment.GetEnvironmentVariable("OLLAMA_TEST_EMBEDDED_MODEL_CACHE"), allowDownload: true);
        var probe = await provider.EmbedQueryAsync("embedding verification", Ct);
        Assert.NotEmpty(probe.Values.ToArray());
        var setupSeconds = stopwatch.Elapsed.TotalSeconds;
        stopwatch.Restart();
        using var selector = new DynamicToolSelector(descriptors, () => provider, NullLogger.Instance);
        (string Query, string Tool)[] queries =
        [
            ("Покажи список доступных дизайн-проектов", "list_documents"),
            ("Enumerate the editable design documents", "list_documents"),
            ("Установи существующую иллюстрацию как обложку дизайн-проекта", "set_document_cover"),
            ("Replace the project thumbnail with an existing image", "set_document_cover"),
            ("На каких слоях используется эта картинка?", "find_asset_usages"),
            ("Find where this saved image is referenced", "find_asset_usages"),
            ("Нарисуй экран прототипа в темной теме в PNG", "render_screen"),
            ("Render a dark theme screenshot of this screen", "render_screen"),
            ("Покажи вычисленные координаты и размеры элементов экрана", "get_screen_layout"),
            ("Find the computed layout bounds of the screen nodes", "get_screen_layout"),
            ("Проверь, где используется этот токен оформления", "get_token_usages"),
            ("List design token dependencies across both themes", "get_token_usages"),
            ("Покажи журналы ошибок упавших заданий GitHub Actions", "get_job_logs"),
            ("Download failed workflow job logs", "get_job_logs"),
            ("Покажи содержимое файла в репозитории GitHub", "get_file_contents"),
            ("Read source file contents from a repository", "get_file_contents"),
            ("Получить список прогонов автоматической сборки GitHub", "actions_list"),
            ("List GitHub Actions workflow runs", "actions_list"),
            ("История коммитов указанной ветки", "list_commits"),
            ("List recent commits of a repository branch", "list_commits"),
            ("Найди тикет на GitHub про падение авторизации", "search_issues"),
            ("Find issues related to failed authentication", "search_issues"),
            ("Найди определение конкретного класса в исходниках GitHub", "search_code"),
            ("Search GitHub source code for a class definition", "search_code")
        ];
        List<object> trace = [];
        int top1 = 0, top6 = 0;
        foreach (var (query, expected) in queries)
        {
            var selected = (await selector.SelectAsync(query, 6, Ct)).Select(t => t.RegisteredName).ToArray();
            var rank = Array.IndexOf(selected, expected) + 1;
            top1 += rank == 1 ? 1 : 0;
            top6 += rank > 0 ? 1 : 0;
            trace.Add(new { query, expected, rank, selected });
        }
        var output = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_CATALOG_TEST_OUTPUT");
        if (!string.IsNullOrWhiteSpace(output))
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { embeddingModel, dimensions = probe.Values.Length, setupSeconds, selectionSeconds = stopwatch.Elapsed.TotalSeconds, catalogSize = catalog.Length, top1, top6, count = queries.Length, trace },
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }), Ct);
        Assert.True(top6 >= queries.Length * 0.6, $"Top-6 {top6}/{queries.Length}; top-1 {top1}/{queries.Length}.");
    }

    [Fact]
    public async Task RealModelEnglishDiscovery()
    {
        var path = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_CATALOG_TEST_FILE");
        var endpoint = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_URL");
        var model = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_MODEL");
        var output = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_OUTPUT");
        Assert.SkipUnless(path is not null && endpoint is not null && model is not null && output is not null, "Opt-in local model experiment.");
        var catalog = JsonSerializer.Deserialize<CatalogEntry[]>(await File.ReadAllTextAsync(path!, Ct),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        System.Collections.Concurrent.ConcurrentQueue<string> invoked = new();
        var descriptors = catalog.Select(entry => new AgenticRegisteredTool(
            entry.Name, entry.Server, entry.Name, "mcp", null, false,
            AIFunctionFactory.Create(() =>
            {
                invoked.Enqueue(entry.Name);
                return "FIXTURE-" + entry.Name.ToUpperInvariant();
            }, entry.Name, entry.Description), entry.Description, false)).ToArray();
        using var provider = new EmbeddedEmbeddingProvider(Environment.GetEnvironmentVariable("OLLAMA_TEST_EMBEDDED_MODEL_CACHE"), allowDownload: true);
        using var selector = new DynamicToolSelector(descriptors, () => provider, NullLogger.Instance);
        var openai = new OpenAIClient(new ApiKeyCredential("local-eval"), new OpenAIClientOptions { Endpoint = new Uri(endpoint!) });
        (string Query, string Tool)[] queries =
        [
            ("Покажи список доступных дизайн-проектов.", "list_documents"),
            ("На каких слоях используется эта картинка?", "find_asset_usages"),
            ("Покажи вычисленные координаты и размеры элементов экрана.", "get_screen_layout"),
            ("Покажи журналы ошибок упавших заданий GitHub Actions.", "get_job_logs"),
            ("Установи существующую иллюстрацию как обложку дизайн-проекта.", "set_document_cover"),
            ("Нарисуй экран прототипа в темной теме в PNG.", "render_screen")
        ];
        foreach (var (query, expected) in queries)
        {
            invoked.Clear();
            var initial = (await selector.SelectAsync(query, 6, Ct)).Select(t => t.RegisteredName).ToArray();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            using var trace = new DiscoveryTraceClient(openai.GetChatClient(model!).AsIChatClient());
            var options = new HarnessAgentOptions
            {
                Name = "Tool discovery verification",
                ChatOptions = new ChatOptions
                {
                    Instructions = "Complete the requested operation using tools. This is a safe simulated tool catalog; the fixture tools take no arguments and return a confirmation token. Return the actual token after calling the correct tool; never invent it.",
                    ModelId = model,
                    Temperature = 0,
                    MaxOutputTokens = 384,
                    Tools = descriptors.Select(t => t.Tool).ToList(),
                    ToolMode = ChatToolMode.Auto
                },
                DisableTodoProvider = true,
                DisableAgentModeProvider = true,
                DisableFileMemory = true,
                DisableWebSearch = true,
                DisableAgentSkillsProvider = true,
                DisableOpenTelemetry = true,
                DisableCompaction = true
            };
            new DynamicToolContextProvider(selector, descriptors).Configure(options);
            var agent = trace.AsHarnessAgent(options);
            var text = new StringBuilder();
            string? error = null;
            try
            {
                var session = await agent.CreateSessionAsync(timeout.Token);
                await foreach (var update in agent.RunStreamingAsync([new ChatMessage(ChatRole.User, query)], session, cancellationToken: timeout.Token))
                    text.Append(update.Text);
            }
            catch (Exception ex) when (!Ct.IsCancellationRequested)
            {
                error = ex.GetType().Name + ": " + ex.Message;
            }
            var successful = error is null && invoked.SequenceEqual([expected]) && text.ToString().Contains("FIXTURE-" + expected.ToUpperInvariant(), StringComparison.OrdinalIgnoreCase);
            var result = new { model, query, expected, initial, invoked = invoked.ToArray(), trace = trace.Calls, answer = text.ToString(), error, successful };
            var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await File.AppendAllTextAsync(output!, json + "\n", Ct);
            Console.WriteLine(json);
        }
    }

    private sealed class DiscoveryTraceClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public List<object> Calls { get; } = [];

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (Calls.Count >= 8)
                throw new InvalidOperationException("Experiment call limit reached.");
            var materialized = messages.ToArray();
            Calls.Add(new
            {
                available = options?.Tools?.Select(t => t.Name).ToArray(),
                previousCalls = materialized.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => new { c.Name, c.Arguments }).ToArray()
            });
            await foreach (var update in base.GetStreamingResponseAsync(materialized, options, cancellationToken))
                yield return update;
        }
    }

    private sealed record CatalogEntry(string Server, string Name, string Description);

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
            Task.FromResult(new EmbeddingVector(text.Contains("Read the requested source file", StringComparison.OrdinalIgnoreCase) ? [0f, 1f] : [1f, 0f]));
    }

    private sealed class ScriptedClient : IChatClient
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
                    new Dictionary<string, object?> { ["query"] = "Read the requested source file" })])
                { FinishReason = ChatFinishReason.ToolCalls };
            }
            else if (Steps == 2)
            {
                var function = Assert.IsAssignableFrom<AIFunctionDeclaration>(Assert.Single(tools, t => t.Name == "hidden_target"));
                Assert.True(function.JsonSchema.GetProperty("properties").TryGetProperty("path", out _));
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("execute", "hidden_target",
                    new Dictionary<string, object?> { ["path"] = "README.md" })])
                { FinishReason = ChatFinishReason.ToolCalls };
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
