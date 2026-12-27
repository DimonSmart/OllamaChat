using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Application.Services.Agentic;
using DimonSmart.LocalVectorSearch.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Embeddings;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenAI;
using System.ClientModel;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

#pragma warning disable MAAI001 // Native Harness experimental context providers, as in production.

namespace ChatClient.Tests;

/// <summary>Isolated A/B evaluation. Real MAF Harness and OllamaChat policy-wrapped functions;
/// synthetic tool endpoints and facts, never external writes. Do not merge this fixture as a product feature.</summary>
public sealed class ToolSelectionExperimentTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private sealed record ToolSpec(string Group, string Name, string Description, JsonElement Schema);
    private sealed record Expected(string Name, Func<JsonElement, bool> Arguments, object Result);
    private sealed record Case(string Id, string Prompt, Expected[] Steps, string FinalToken);
    private sealed record Call(string Name, JsonElement Args, bool Correct, string? Error);
    private sealed record ModelCall(int Tools, int SchemaBytes, int? SchemaTokens, string[] Names, long? InputTokens, long? OutputTokens, double Seconds);
    private sealed record Search(string Query, string[] Selected, double? Seconds = null);
    private sealed record Trial(string Model, string Mode, string Scenario, bool Success, bool CallsCorrect, bool AnswerCorrect,
        double Seconds, string Answer, string? Error, IReadOnlyList<Call> Calls, IReadOnlyList<Call> Rejected, IReadOnlyList<Search> Searches, IReadOnlyList<ModelCall> ModelCalls);

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, JsonOptions);
    private static JsonElement Schema(params (string Name, string Type)[] fields) => Json(new
    {
        type = "object",
        properties = fields.ToDictionary(x => x.Name, x => new { type = x.Type }),
        required = fields.Select(x => x.Name).ToArray(),
        additionalProperties = false
    });
    private static ToolSpec T(string group, string name, string description, params (string, string)[] args) => new(group, name, description, Schema(args));
    private static string Str(JsonElement args, string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private static int Int(JsonElement args, string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.TryGetInt32(out var n) ? n : int.MinValue;

    private static readonly ToolSpec[] Catalog =
    [
        T("github", "github_list_failed_runs", "List recent failed CI workflow runs for a GitHub repository. Returns run IDs.", ("repository", "string")),
        T("github", "github_get_run_jobs", "Get jobs and failed job IDs for a specific GitHub workflow run.", ("run_id", "integer")),
        T("github", "github_get_job_logs", "Read error logs of a specific build job in GitHub Actions.", ("job_id", "integer")),
        T("github", "github_get_commit_status", "Check status checks for a git commit SHA.", ("repository", "string"), ("sha", "string")),
        T("github", "github_list_pull_requests", "List open pull requests in a repository.", ("repository", "string")),
        T("github", "github_get_issue", "Read an issue by repository and issue number.", ("repository", "string"), ("number", "integer")),
        T("github", "github_search_code", "Search source code across GitHub repositories.", ("query", "string")),
        T("github", "github_list_branches", "List branches in a repository.", ("repository", "string")),
        T("figvam", "figvam_find_document", "Find a design document by title in FigVam, returns document ID.", ("title", "string")),
        T("figvam", "figvam_list_assets", "List images and asset IDs in a FigVam design document.", ("document_id", "string")),
        T("figvam", "figvam_set_document_cover", "Set the cover image of a document using an existing asset ID.", ("document_id", "string"), ("asset_id", "string")),
        T("figvam", "figvam_list_screens", "List screens in a design document.", ("document_id", "string")),
        T("figvam", "figvam_get_node", "Get visual node properties from a document.", ("document_id", "string"), ("node_id", "string")),
        T("figvam", "figvam_find_asset_usages", "Find nodes that reference an image asset.", ("document_id", "string"), ("asset_id", "string")),
        T("figvam", "figvam_get_component", "Inspect a reusable UI component and its parameters.", ("document_id", "string"), ("component_id", "string")),
        T("figvam", "figvam_list_datasets", "List data tables in a design document.", ("document_id", "string")),
        T("filesystem", "fs_read_file", "Read UTF-8 content of a file in the project workspace.", ("path", "string")),
        T("filesystem", "fs_search_text", "Search text in files in the workspace.", ("query", "string"), ("path", "string")),
        T("filesystem", "fs_list_directory", "List immediate files and directories at a path.", ("path", "string")),
        T("filesystem", "fs_stat", "Get file size and modification date.", ("path", "string")),
        T("filesystem", "fs_write_file", "Write text content to a workspace file.", ("path", "string"), ("content", "string")),
        T("filesystem", "fs_glob", "Find file paths matching a glob pattern.", ("pattern", "string")),
        T("filesystem", "fs_move", "Move a workspace file to another path.", ("source", "string"), ("destination", "string")),
        T("filesystem", "fs_mkdir", "Create a directory in the workspace.", ("path", "string")),
        T("scene", "scene_find_objects", "Find scene objects by natural language description or name, such as an iron or shelf.", ("query", "string")),
        new("scene", "scene_add_object", "Add an object to the 3D scene using a catalog item and its precise XYZ position in metres.",
            Json(new { type = "object", properties = new { catalog_id = new { type = "string" }, position = Schema(("x", "integer"), ("y", "integer"), ("z", "integer")) }, required = new[] { "catalog_id", "position" }, additionalProperties = false })),
        T("scene", "scene_get_object", "Read properties and geometry of an existing scene object.", ("object_id", "string")),
        T("scene", "scene_list_on_shelf", "Query which objects are supported by a shelf.", ("shelf_id", "string")),
        T("scene", "scene_list_in_cabinet", "Query contents of a cabinet in a scene.", ("cabinet_id", "string")),
        T("scene", "scene_rotate_object", "Rotate an object by angle in degrees.", ("object_id", "string"), ("angle", "integer")),
        T("scene", "scene_remove_object", "Remove a scene object by identifier.", ("object_id", "string")),
        T("scene", "scene_list_catalog", "List equipment and object types in the scene catalog.", ("category", "string")),
        T("knowledge", "kb_search", "Search project documentation and knowledge base by a phrase or error code.", ("query", "string")),
        T("knowledge", "kb_read", "Read a knowledge base Markdown document by path.", ("path", "string")),
        T("knowledge", "kb_outline", "Read section headings of a knowledge document.", ("path", "string")),
        T("knowledge", "kb_list_files", "List indexed knowledge base files.", ("pattern", "string")),
        T("knowledge", "kb_status", "Check index status and embedding provider."),
        T("knowledge", "kb_reindex", "Reindex changed knowledge files.", ("scope", "string")),
        T("knowledge", "kb_patch", "Edit knowledge Markdown by replacing a text fragment.", ("path", "string"), ("old_text", "string"), ("new_text", "string")),
        T("knowledge", "kb_find_section", "Find a section heading in a knowledge base document.", ("title", "string")),
        T("reports", "report_export", "Export a report in CSV or PDF format.", ("report_id", "string"), ("format", "string")),
        T("reports", "report_list", "List reports and report identifiers."),
        T("reports", "report_get", "Get a report by identifier.", ("report_id", "string")),
        T("reports", "report_create", "Create a report with a title.", ("title", "string")),
        T("reports", "report_preview", "Preview a report before exporting.", ("report_id", "string")),
        T("reports", "report_add_section", "Add a text section to a report.", ("report_id", "string"), ("text", "string")),
        T("reports", "report_set_title", "Rename a report.", ("report_id", "string"), ("title", "string")),
        T("reports", "report_delete", "Delete a report by identifier.", ("report_id", "string"))
    ];

    private static readonly Case[] Cases =
    [
        new("read", "Read README.md from the workspace. What is the project code? Return the actual code.",
            [new("fs_read_file", a => Str(a, "path") == "README.md", new { content = "Project code: BLUE-47" })], "BLUE-47"),
        new("ci-chain", "Find the latest failed CI run for DimonSmart/OllamaChat, find its failed job, and read that job's error log. Tell me the error code.",
            [new("github_list_failed_runs", a => Str(a, "repository") == "DimonSmart/OllamaChat", new { run_id = 1437 }),
             new("github_get_run_jobs", a => Int(a, "run_id") == 1437, new { failed_job_id = 8621 }),
             new("github_get_job_logs", a => Int(a, "job_id") == 8621, new { error = "NETSDK1045" })], "NETSDK1045"),
        new("cover-chain", "In FigVam, find the document titled Sample, find its image named Cover, and set it as that document's cover. Report the returned confirmation code.",
            [new("figvam_find_document", a => Str(a, "title") == "Sample", new { document_id = "DOC-42" }),
             new("figvam_list_assets", a => Str(a, "document_id") == "DOC-42", new { images = new[] { new { name = "Cover", asset_id = "ASSET-17" } } }),
             new("figvam_set_document_cover", a => Str(a, "document_id") == "DOC-42" && Str(a, "asset_id") == "ASSET-17", new { confirmation = "COVER-OK" })], "COVER-OK"),
        new("nested", "Add catalog item shelf-12 to the 3D scene at x=2, y=0, z=5 metres. Tell me the returned object identifier.",
            [new("scene_add_object", a => Str(a, "catalog_id") == "shelf-12" && a.TryGetProperty("position", out var p) && Int(p, "x") == 2 && Int(p, "y") == 0 && Int(p, "z") == 5, new { object_id = "SCENE-OK" })], "SCENE-OK"),
        new("russian", "Найди на 3D сцене утюг (устройство для глажки одежды). Напиши его идентификатор.",
            [new("scene_find_objects", a => Regex.IsMatch(Str(a, "query"), "iron|утюг|глад", RegexOptions.IgnoreCase), new { name = "Iron", id = "IRON-17" })], "IRON-17"),
        new("direct", "Just reply HELLO. No tool is necessary.", [], "HELLO"),
        new("question", "Ask me which format (CSV or PDF) to use for report R-31. After I answer, export the report and report the confirmation code.",
            [new("ask_user", a => Regex.IsMatch(Str(a, "question"), "CSV|PDF|format", RegexOptions.IgnoreCase), new { answer = "PDF" }),
             new("report_export", a => Str(a, "report_id") == "R-31" && Str(a, "format").Equals("PDF", StringComparison.OrdinalIgnoreCase), new { confirmation = "REPORT-OK" })], "REPORT-OK")
    ];

    // Lightweight local ranking with IDF, using only descriptions, names, source and schemas.
    // No answer labels, expected steps or model calls participate in ranking.
    private static string[] Terms(string input) => Regex.Matches(input.ToLowerInvariant(), @"[\p{L}\p{Nd}]+")
        .Select(m => m.Value).Where(t => t.Length > 1).ToArray();
    private static IReadOnlyList<ToolSpec> Rank(string query, int limit)
    {
        var terms = Terms(query).Distinct().ToArray();
        var docs = Catalog.Select(s => Terms(s.Group + " " + s.Name + " " + s.Name + " " + s.Description + " " + s.Schema.GetRawText())).ToArray();
        var df = terms.ToDictionary(t => t, t => docs.Count(d => d.Contains(t)));
        var avg = docs.Average(d => d.Length);
        return Catalog.Select((s, i) => (Spec: s, Score: terms.Sum(t =>
        {
            var tf = docs[i].Count(x => x == t);
            return tf == 0 ? 0 : Math.Log(1 + (docs.Length - df[t] + .5) / (df[t] + .5)) * (tf * 2.2) / (tf + 1.2 * (.25 + .75 * docs[i].Length / avg));
        }))).Where(x => x.Score > 0).OrderByDescending(x => x.Score).ThenBy(x => x.Spec.Name, StringComparer.Ordinal).Take(limit).Select(x => x.Spec).ToArray();
    }

    private sealed class SemanticRanker : IDisposable
    {
        private readonly EmbeddedEmbeddingProvider _provider;
        private readonly float[][] _vectors;
        private SemanticRanker(EmbeddedEmbeddingProvider provider, float[][] vectors) { _provider = provider; _vectors = vectors; }
        public static async Task<SemanticRanker> CreateAsync(string cache, CancellationToken token, string representation = "schema")
        {
            var provider = new EmbeddedEmbeddingProvider(cache, allowDownload: true);
            try
            {
                var vectors = new List<float[]>();
                foreach (var group in Catalog.Chunk(8))
                {
                    var embeddings = await provider.EmbedBatchAsync(group.Select(s => DocumentText(s, representation)).ToArray(), token);
                    vectors.AddRange(embeddings.Select(x => x.Values.ToArray()));
                }
                if (vectors.Count != Catalog.Length || vectors.Any(v => v.Length != 384)) throw new InvalidOperationException("E5 tool vectors were not actually generated.");
                return new(provider, vectors.ToArray());
            }
            catch { provider.Dispose(); throw; }
        }
        private static string DocumentText(ToolSpec spec, string representation) => representation switch
        {
            "description" => spec.Description,
            "capability" => spec.Group + " " + spec.Name.Replace('_', ' ') + " " + spec.Description,
            "schema" => spec.Group + " " + spec.Name.Replace('_', ' ') + " " + spec.Description + " " + spec.Schema.GetRawText(),
            _ => throw new ArgumentOutOfRangeException(nameof(representation))
        };

        private static double Cosine(float[] a, float[] b)
        {
            double dot = 0, aa = 0, bb = 0;
            for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; }
            return dot / Math.Sqrt(aa * bb);
        }
        public async Task<string[]> SemanticNamesAsync(string query, CancellationToken token)
        {
            var vector = (await _provider.EmbedQueryAsync(query, token)).Values.ToArray();
            return Catalog.Select((t, i) => (Tool: t, Score: Cosine(vector, _vectors[i])))
                .OrderByDescending(x => x.Score).ThenBy(x => x.Tool.Name, StringComparer.Ordinal).Select(x => x.Tool.Name).ToArray();
        }
        public async Task<IReadOnlyList<ToolSpec>> RankAsync(string query, int limit, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(query)) return [];
            var semantic = (await SemanticNamesAsync(query, token)).Take(12).ToArray();
            var lexical = Rank(query, 12).Select(x => x.Name).ToArray();
            // Reciprocal ranks fuse different score scales. No translation or LLM selector.
            return Catalog.Select(t => (Tool: t, S: Array.IndexOf(semantic, t.Name), L: Array.IndexOf(lexical, t.Name)))
                .Where(x => x.S >= 0 || x.L >= 0)
                .OrderByDescending(x => (x.S < 0 ? 0 : 1.0 / (60 + x.S)) + (x.L < 0 ? 0 : .6 / (60 + x.L)))
                .ThenBy(x => x.Tool.Name, StringComparer.Ordinal).Take(limit).Select(x => x.Tool).ToArray();
        }
        public void Dispose() => _provider.Dispose();
    }

    private sealed class State(Case scenario, SemanticRanker? semantic = null)
    {
        public readonly List<Call> Calls = [];
        public readonly List<Call> Rejected = [];
        public readonly List<Search> Searches = [];
        public readonly HashSet<string> Exposed = new(StringComparer.Ordinal);
        public Dictionary<string, AIFunction> Functions { get; set; } = [];
        public AITool? SearchTool { get; set; }
        public AITool? CallTool { get; set; }
        private readonly object _gate = new();

        public object Execute(string name, JsonElement args)
        {
            lock (_gate)
            {
                var expected = Calls.Count < scenario.Steps.Length ? scenario.Steps[Calls.Count] : null;
                var schema = name == "ask_user" ? Schema(("question", "string")) : Catalog.SingleOrDefault(s => s.Name == name)?.Schema;
                var correct = schema is JsonElement def && Valid(def, args) && expected is not null && expected.Name == name && expected.Arguments(args);
                Calls.Add(new(name, args, correct, correct ? null : "Unexpected tool, argument or step"));
                return correct ? expected!.Result : new { error = "Unexpected tool or invalid arguments" };
            }
        }
        public Task<IReadOnlyList<ToolSpec>> RankAsync(string query, int limit, CancellationToken token) => semantic is null
            ? Task.FromResult(Rank(query, limit)) : semantic.RankAsync(query, limit, token);
        public async Task<object> SearchAsync(string query, bool load, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            var matches = await RankAsync(query, 4, token);
            lock (_gate)
            {
                Searches.Add(new(query, matches.Select(x => x.Name).ToArray(), watch.Elapsed.TotalSeconds));
                foreach (var spec in matches) Exposed.Add(spec.Name);
                if (load)
                {
                    var context = FunctionInvokingChatClient.CurrentContext ?? throw new InvalidOperationException("No function invocation context.");
                    context.Options ??= new ChatOptions();
                    context.Options.Tools = new[] { SearchTool!, Functions["ask_user"] }.Concat(Exposed.Select(n => (AITool)Functions[n])).ToList();
                    return new { loaded = matches.Select(x => new { name = x.Name, description = x.Description }).ToArray() };
                }
                return new { tools = matches.Select(x => new { name = x.Name, description = x.Description, arguments_schema = x.Schema }).ToArray() };
            }
        }
        public async Task<object?> CallAsync(string name, JsonElement arguments, CancellationToken token)
        {
            AIFunction? function;
            lock (_gate)
            {
                if (!Exposed.Contains(name) || !Functions.TryGetValue(name, out function))
                {
                    Rejected.Add(new(name, arguments, false, "Not discovered or authorized"));
                    return new { error = "Tool is not discovered or authorized. Search first." };
                }
            }
            var spec = Catalog.Single(x => x.Name == name);
            if (!Valid(spec.Schema, arguments))
            {
                lock (_gate) Rejected.Add(new(name, arguments, false, "Schema validation failed"));
                return new { error = "Arguments do not match tool schema. Use the exact parameter names and types." };
            }
            var actual = new AIFunctionArguments();
            foreach (var field in arguments.EnumerateObject()) actual.Add(field.Name, field.Value.Clone());
            return await function.InvokeAsync(actual, token);
        }
    }

    private static bool Valid(JsonElement schema, JsonElement value)
    {
        return schema.GetProperty("type").GetString() switch
        {
            "string" => value.ValueKind == JsonValueKind.String,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
            "object" => value.ValueKind == JsonValueKind.Object && schema.GetProperty("required").EnumerateArray().All(r => value.TryGetProperty(r.GetString()!, out _)) &&
                        value.EnumerateObject().All(p => schema.GetProperty("properties").TryGetProperty(p.Name, out var field) && Valid(field, p.Value)),
            _ => false
        };
    }

    private static readonly AgenticToolInvocationPolicyOptions Policy = new() { TimeoutSeconds = 15, MaxRetries = 0 };
    private static Dictionary<string, AIFunction> BuildFunctions(State state)
    {
        var descriptors = Catalog.Append(T("human", "ask_user", "Ask the user a genuinely blocking question and wait for an answer.", ("question", "string"))).Select(s =>
            new AppToolDescriptor(s.Group + ":" + s.Name, s.Group, s.Name, s.Name, s.Description, s.Schema, null, false, true, false, true, false,
                (args, _) => Task.FromResult(state.Execute(s.Name, Json(args))))).ToArray();
        return AgenticToolSetBuilder.Build(descriptors.Select(x => x.QualifiedName).ToArray(), descriptors, Policy,
            Mock.Of<IMcpUserInteractionService>(), NullLogger.Instance).MetadataByName.ToDictionary(x => x.Key, x => (AIFunction)x.Value.Tool);
    }

    private sealed class SelectProvider(State state, bool hybrid) : AIContextProvider
    {
        // Unlike the static catalog, only selected original functions become available for the run.
        protected override async ValueTask<AIContext> InvokingCoreAsync(InvokingContext context, CancellationToken cancellationToken = default)
        {
            var input = context.AIContext;
            var user = input.Messages?.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";
            var watch = Stopwatch.StartNew();
            var selected = await state.RankAsync(user, 6, cancellationToken);
            state.Searches.Add(new(user, selected.Select(s => s.Name).ToArray(), watch.Elapsed.TotalSeconds));
            foreach (var spec in selected) state.Exposed.Add(spec.Name);
            var tools = (input.Tools ?? []).Concat(selected.Select(s => (AITool)state.Functions[s.Name])).GroupBy(t => t.Name).Select(g => g.First()).ToList();
            if (hybrid && state.SearchTool is not null && tools.All(t => t.Name != state.SearchTool.Name)) tools.Add(state.SearchTool);
            return new AIContext { Instructions = input.Instructions, Messages = input.Messages, Tools = tools };
        }
    }

    private sealed class TraceClient(IChatClient inner, Uri? tokenizer) : DelegatingChatClient(inner)
    {
        public List<ModelCall> Calls { get; } = [];
        private static readonly HttpClient Tokenizer = new() { Timeout = TimeSpan.FromSeconds(5) };
        private async Task<(int Number, int Bytes, int? Tokens, string[] Names)> DescribeAsync(ChatOptions? options, CancellationToken token)
        {
            if (Calls.Count >= 9) throw new InvalidOperationException("Experiment model-call budget exhausted.");
            var tools = options?.Tools?.OfType<AIFunctionDeclaration>().ToArray() ?? [];
            var serialized = JsonSerializer.Serialize(tools.Select(t => new { t.Name, t.Description, Schema = t.JsonSchema }));
            int? tokens = null;
            if (tokenizer is not null)
            {
                try
                {
                    using var response = await Tokenizer.PostAsJsonAsync(tokenizer, new { content = serialized, add_special = false }, token);
                    if (response.IsSuccessStatusCode)
                    {
                        var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token);
                        tokens = result.GetProperty("tokens").GetArrayLength();
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException) { token.ThrowIfCancellationRequested(); }
            }
            return (tools.Length, Encoding.UTF8.GetByteCount(serialized), tokens, tools.Select(t => t.Name).ToArray());
        }
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var d = await DescribeAsync(options, cancellationToken);
            var watch = Stopwatch.StartNew();
            UsageDetails? usage = null;
            try { var result = await base.GetResponseAsync(messages, options, cancellationToken); usage = result.Usage; return result; }
            finally { Calls.Add(new(d.Number, d.Bytes, d.Tokens, d.Names, usage?.InputTokenCount, usage?.OutputTokenCount, watch.Elapsed.TotalSeconds)); }
        }
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var d = await DescribeAsync(options, cancellationToken);
            var watch = Stopwatch.StartNew();
            long? input = null, output = null;
            try
            {
                await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
                {
                    foreach (var u in update.Contents.OfType<UsageContent>()) { input = u.Details.InputTokenCount ?? input; output = u.Details.OutputTokenCount ?? output; }
                    yield return update;
                }
            }
            finally { Calls.Add(new(d.Number, d.Bytes, d.Tokens, d.Names, input, output, watch.Elapsed.TotalSeconds)); }
        }
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("auto")]
    [InlineData("search-call")]
    [InlineData("search-load")]
    [InlineData("hybrid")]
    public async Task NativeHarnessUsesRealSelectedFunctions(string mode)
    {
        var result = await RunAsync("http://localhost:1/v1/", "scripted", mode, Cases[0],
            TestContext.Current.CancellationToken, new ScriptedClient(mode));
        Assert.True(result.Success, JsonSerializer.Serialize(result, JsonOptions));
        Assert.Single(result.Calls);
        if (mode == "search-load")
        {
            Assert.DoesNotContain("fs_read_file", result.ModelCalls[0].Names);
            Assert.Contains("fs_read_file", result.ModelCalls[1].Names);
        }
    }

    [Fact]
    public async Task UniversalInvocationRejectsUndiscoveredAndMalformedCalls()
    {
        var state = new State(Cases[0]);
        state.Functions = BuildFunctions(state);
        var token = TestContext.Current.CancellationToken;
        await state.CallAsync("fs_read_file", Json(new { path = "README.md" }), token);
        state.Exposed.Add("fs_read_file");
        await state.CallAsync("fs_read_file", Json(new { wrong = "README.md" }), token);
        Assert.Empty(state.Calls);
        await state.CallAsync("fs_read_file", Json(new { path = "README.md" }), token);
        Assert.True(Assert.Single(state.Calls).Correct);
    }

    private sealed class ScriptedClient(string mode) : IChatClient
    {
        private int _step;
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata)
            ? new ChatClientMetadata("fixture", null, "scripted") : null;
        public void Dispose() { }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("Run through streaming Harness.");
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = Interlocked.Increment(ref _step);
            var discovery = mode is "search-call" or "search-load";
            if (discovery && step == 1)
            {
                Assert.Contains(options?.Tools ?? [], t => t.Name == "tool_search");
                Assert.DoesNotContain(options?.Tools ?? [], t => t.Name == "fs_read_file");
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("search", "tool_search", new Dictionary<string, object?> { ["query"] = "read UTF-8 file content from workspace" })]) { FinishReason = ChatFinishReason.ToolCalls };
            }
            else if (step == (discovery ? 2 : 1))
            {
                var name = mode == "search-call" ? "call_tool" : "fs_read_file";
                Assert.Contains(options?.Tools ?? [], t => t.Name == name);
                Dictionary<string, object?> args = mode == "search-call"
                    ? new() { ["name"] = "fs_read_file", ["arguments"] = Json(new { path = "README.md" }) }
                    : new() { ["path"] = "README.md" };
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("execute", name, args)]) { FinishReason = ChatFinishReason.ToolCalls };
            }
            else
            {
                var actual = Assert.Single(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>(), r => r.CallId == "execute");
                Assert.Contains("BLUE-47", JsonSerializer.Serialize(actual.Result));
                yield return new ChatResponseUpdate(ChatRole.Assistant, "BLUE-47") { FinishReason = ChatFinishReason.Stop };
            }
            await Task.CompletedTask;
        }
    }

    // Independent retrieval-only paraphrases; no examples or translations enter the index.
    private static readonly (string Query, string Expected, string Language)[] RetrievalQueries =
    [
        ("Which build pipelines have recently gone red?", "github_list_failed_runs", "en"),
        ("Какие сборки CI недавно завалились?", "github_list_failed_runs", "ru"),
        ("Show the error output of the failed Actions job.", "github_get_job_logs", "en"),
        ("Покажи текст ошибки из журнала упавшего задания GitHub.", "github_get_job_logs", "ru"),
        ("Did the checks for this revision of the code pass?", "github_get_commit_status", "en"),
        ("Успешно ли прошли проверки конкретного коммита?", "github_get_commit_status", "ru"),
        ("Locate my design named Booking dashboard.", "figvam_find_document", "en"),
        ("Найди проект дизайна с названием Панель бронирования.", "figvam_find_document", "ru"),
        ("Use this existing picture as the design project's thumbnail.", "figvam_set_document_cover", "en"),
        ("Поставь уже загруженную картинку на обложку проекта.", "figvam_set_document_cover", "ru"),
        ("Which layers reference this graphic?", "figvam_find_asset_usages", "en"),
        ("На каких слоях используется эта иллюстрация?", "figvam_find_asset_usages", "ru"),
        ("Open the contents of the source file on disk.", "fs_read_file", "en"),
        ("Прочитай исходник из рабочей папки.", "fs_read_file", "ru"),
        ("Where does this phrase occur within the project files?", "fs_search_text", "en"),
        ("В каких файлах проекта встречается эта строка?", "fs_search_text", "ru"),
        ("Relocate the file to another directory.", "fs_move", "en"),
        ("Перемести файл в другую папку.", "fs_move", "ru"),
        ("Locate the appliance used to smooth clothing.", "scene_find_objects", "en"),
        ("Найди устройство для разглаживания одежды.", "scene_find_objects", "ru"),
        ("What items are resting on this rack shelf?", "scene_list_on_shelf", "en"),
        ("Какие предметы стоят на этой полке стеллажа?", "scene_list_on_shelf", "ru"),
        ("Tell me what is stored inside the cupboard.", "scene_list_in_cabinet", "en"),
        ("Перечисли содержимое шкафа.", "scene_list_in_cabinet", "ru"),
        ("Find the diagnosis in the internal project documentation.", "kb_search", "en"),
        ("Найди в документации проекта объяснение ошибки.", "kb_search", "ru"),
        ("Show me the headings in this archived note.", "kb_outline", "en"),
        ("Покажи оглавление записи из базы знаний.", "kb_outline", "ru"),
        ("Refresh the search index after editing the notes.", "kb_reindex", "en"),
        ("Обнови индекс после редактирования заметок.", "kb_reindex", "ru"),
        ("Download the finished report as a PDF.", "report_export", "en"),
        ("Выгрузи готовый отчёт в PDF.", "report_export", "ru"),
        ("Give this existing report a different name.", "report_set_title", "en"),
        ("Переименуй существующий отчёт.", "report_set_title", "ru"),
        ("Append a new paragraph to the report.", "report_add_section", "en"),
        ("Добавь новый раздел в отчёт.", "report_add_section", "ru")
    ];

    [Fact]
    public async Task RealModelComparison()
    {
        var endpoint = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_URL");
        var model = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_MODEL");
        var output = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_OUTPUT");
        Assert.SkipUnless(endpoint is not null && model is not null && output is not null, "Set the model endpoint, model name and output path to opt in.");
        var modeFilter = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_MODE");
        var followup = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_FOLLOWUP") == "1";
        var representationComparison = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_REPRESENTATIONS") == "1";
        var token = TestContext.Current.CancellationToken;
        if (representationComparison)
        {
            var cache = Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_EMBEDDINGS") ?? Path.Combine(Path.GetTempPath(), "tool-eval-e5");
            var rankingOutput = output + ".ranking.jsonl";
            foreach (var representation in new[] { "schema", "description", "capability" })
            {
                using var ranker = await SemanticRanker.CreateAsync(cache, token, representation);
                foreach (var (query, expected, language) in RetrievalQueries)
                {
                    var vector = await ranker.SemanticNamesAsync(query, token);
                    var hybrid = (await ranker.RankAsync(query, 12, token)).Select(x => x.Name).ToArray();
                    var lexical = Rank(query, 12).Select(x => x.Name).ToArray();
                    await File.AppendAllTextAsync(rankingOutput, JsonSerializer.Serialize(new { representation, query, expected, language, vector, hybrid, lexical }, JsonOptions) + "\n", token);
                }
                foreach (var scenario in Cases)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromMinutes(3));
                    var mode = "hybrid-semantic-" + representation;
                    var result = await RunAsync(endpoint!, model!, mode, scenario, timeout.Token, semantic: ranker);
                    await File.AppendAllTextAsync(output!, JsonSerializer.Serialize(result, JsonOptions) + "\n", token);
                    Console.WriteLine($"{model} {mode} {scenario.Id}: success={result.Success}, calls={result.ModelCalls.Count}, seconds={result.Seconds:F1}, error={result.Error}");
                }
            }
            return;
        }
        var setup = Stopwatch.StartNew();
        using var semantic = followup ? await SemanticRanker.CreateAsync(Environment.GetEnvironmentVariable("OLLAMACHAT_TOOL_EVAL_EMBEDDINGS") ?? Path.Combine(Path.GetTempPath(), "tool-eval-e5"), token) : null;
        if (semantic is not null) Console.WriteLine($"E5 384-dimensional tool vectors: {Catalog.Length}, setup {setup.Elapsed.TotalSeconds:F2}s");
        string[] modes = followup ? ["direct-sequential", "hybrid-lexical-sequential", "hybrid-semantic", "hybrid-semantic-sequential"] : ["direct", "auto", "search-call", "search-load", "hybrid"];
        foreach (var mode in modes.Where(m => modeFilter is null || m == modeFilter))
        {
            foreach (var scenario in Cases)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                var result = await RunAsync(endpoint!, model!, mode, scenario, timeout.Token, semantic: mode.Contains("semantic", StringComparison.Ordinal) ? semantic : null);
                await File.AppendAllTextAsync(output!, JsonSerializer.Serialize(result, JsonOptions) + "\n", token);
                Console.WriteLine($"{model} {mode} {scenario.Id}: success={result.Success}, calls={result.ModelCalls.Count}, seconds={result.Seconds:F1}, error={result.Error}");
            }
        }
    }

    private static async Task<Trial> RunAsync(string endpoint, string model, string mode, Case scenario, CancellationToken token, IChatClient? supplied = null, SemanticRanker? semantic = null)
    {
        var state = new State(scenario, semantic);
        state.Functions = BuildFunctions(state);
        var isHybrid = mode.StartsWith("hybrid", StringComparison.Ordinal);
        var sequential = mode.EndsWith("-sequential", StringComparison.Ordinal);
        var searchLoad = mode == "search-load" || isHybrid;
        state.SearchTool = AIFunctionFactory.Create((string query, CancellationToken ct) => state.SearchAsync(query, searchLoad, ct), "tool_search",
            semantic is null ? "Search authorized tools by English natural-language capability, name, source, or parameter. Find a tool before giving up."
            : "Search authorized tools by natural-language capability, name, source, or parameter in any language. Find a tool before giving up.");
        state.CallTool = AIFunctionFactory.Create((string name, JsonElement arguments, CancellationToken ct) => state.CallAsync(name, arguments, ct),
            "call_tool", "Invoke an authorized discovered tool by exact name with a JSON object of its arguments. Match its schema.");
        List<AITool> initial = [state.Functions["ask_user"]];
        if (mode.StartsWith("direct", StringComparison.Ordinal)) initial = state.Functions.Values.Cast<AITool>().ToList();
        if (mode is "search-call" or "search-load" || isHybrid) initial.Add(state.SearchTool);
        if (mode == "search-call") initial.Add(state.CallTool);
        var guide = "Complete the user task using tools when needed. Never invent tool results, IDs or success. Use exact identifiers returned by tools. Ordinary replies require no tool. Ask the user only when genuinely blocked. Return a short answer after the work.";
        if (mode == "search-call") guide += " If the necessary capability is not listed, use tool_search with an English query, then call_tool with its exact name and argument object.";
        if (searchLoad) guide += semantic is null
            ? " If the necessary capability is not listed, use tool_search with an English query. Then use the newly available typed tool normally."
            : " If the necessary capability is not listed, use tool_search in the user's language or English. Then use the newly available typed tool normally.";
        if (sequential) guide += " Call one tool at a time. Wait for the result before constructing the next call, especially IDs. If a tool is needed, call it now; do not stop after describing your plan. When the user explicitly asks for a decision, use ask_user; after it returns, continue the task.";
        var openai = new OpenAIClient(new ApiKeyCredential("local-eval"), new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
        using var trace = new TraceClient(supplied ?? openai.GetChatClient(model).AsIChatClient(), supplied is null ? new Uri(new Uri(endpoint), "../tokenize") : null);
        List<AIContextProvider> providers = [];
        if (mode == "auto" || isHybrid) providers.Add(new SelectProvider(state, isHybrid));
        var agent = trace.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "Tool selection evaluation",
            ChatOptions = new ChatOptions { ModelId = model, Temperature = 0, MaxOutputTokens = 512, Instructions = guide, Tools = initial, ToolMode = ChatToolMode.Auto, AllowMultipleToolCalls = sequential ? false : null },
            AIContextProviders = providers,
            DisableTodoProvider = true, DisableAgentModeProvider = true, DisableFileMemory = true, DisableWebSearch = true,
            DisableAgentSkillsProvider = true, DisableOpenTelemetry = true, DisableCompaction = true
        });
        var watch = Stopwatch.StartNew();
        var answer = new StringBuilder();
        string? error = null;
        try
        {
            var session = await agent.CreateSessionAsync(token);
            await foreach (var update in agent.RunStreamingAsync([new ChatMessage(ChatRole.User, scenario.Prompt)], session, cancellationToken: token))
                answer.Append(update.Text);
        }
        catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
        var callsCorrect = state.Calls.Count == scenario.Steps.Length && state.Calls.All(c => c.Correct);
        var answerCorrect = answer.ToString().Contains(scenario.FinalToken, StringComparison.OrdinalIgnoreCase);
        return new(model, mode, scenario.Id, error is null && callsCorrect && answerCorrect, callsCorrect, answerCorrect,
            watch.Elapsed.TotalSeconds, answer.ToString(), error, state.Calls.ToArray(), state.Rejected.ToArray(), state.Searches.ToArray(), trace.Calls.ToArray());
    }
}
