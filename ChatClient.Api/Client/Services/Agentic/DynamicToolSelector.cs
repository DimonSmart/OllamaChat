using ChatClient.Api.Services.Rag;
using DimonSmart.LocalVectorSearch.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Embeddings;
using System.Text.RegularExpressions;

namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>Ranks only the already-authorized runtime catalog. Embeddings represent the original tool name and purpose, not call schemas or binding parameters.</summary>
internal sealed class DynamicToolSelector(
    IReadOnlyList<AgenticRegisteredTool> catalog,
    Func<IEmbeddingProvider> getEmbeddingProvider,
    ILogger logger,
    Func<AgenticRegisteredTool, string>? documentText = null) : IDisposable
{
    private readonly SemaphoreSlim indexGate = new(1, 1);
    private IReadOnlyDictionary<string, float[]>? vectors;
    private static readonly Regex TermsPattern = new(@"[\p{L}\p{Nd}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static Func<IEmbeddingProvider> EmbeddedProvider(EmbeddedEmbeddingProviderPool pool, string modelName) =>
        () => pool.Get(string.IsNullOrWhiteSpace(modelName) ? EmbeddedModels.DefaultName : modelName);

    internal async Task<IReadOnlyList<AgenticRegisteredTool>> SelectAsync(
        string query, int limit, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query) || limit <= 0)
            return [];

        var queryTerms = Terms(query);
        var semantic = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var provider = getEmbeddingProvider();
            var index = await GetIndexAsync(provider, cancellationToken);
            if (index.Count > 0)
            {
                var queryVector = EmbeddingGeneratorResolver.Normalize((await provider.EmbedQueryAsync(query, cancellationToken)).Values);
                foreach (var (name, value) in index)
                {
                    if (value.Length != queryVector.Length)
                        throw new InvalidOperationException("Tool embedding dimensions do not match.");
                    double score = 0;
                    for (int i = 0; i < value.Length; i++)
                        score += (double)value[i] * queryVector[i];
                    semantic[name] = score;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Local tool embeddings unavailable; using name and description matching.");
            semantic.Clear();
        }

        return catalog.Select(tool =>
            {
                var exact = ContainsName(query, tool.RegisteredName) || ContainsName(query, tool.ToolName);
                var lexical = Terms(tool.RegisteredName + " " + tool.ServerName + " " + tool.PurposeDescription)
                    .Intersect(queryTerms, StringComparer.Ordinal).Count();
                return (Tool: tool, Exact: exact, Score: semantic.GetValueOrDefault(tool.RegisteredName, double.NegativeInfinity), Lexical: lexical);
            })
            .Where(item => item.Exact || double.IsFinite(item.Score) || item.Lexical > 0)
            .OrderByDescending(item => item.Exact)
            .ThenByDescending(item => item.Score)
            .ThenByDescending(item => item.Lexical)
            .ThenBy(item => item.Tool.RegisteredName, StringComparer.Ordinal)
            .Take(limit).Select(item => item.Tool).ToArray();
    }

    private async Task<IReadOnlyDictionary<string, float[]>> GetIndexAsync(IEmbeddingProvider provider, CancellationToken cancellationToken)
    {
        await indexGate.WaitAsync(cancellationToken);
        try
        {
            if (vectors is not null)
                return vectors;

            var documents = catalog.Select(tool => (tool.RegisteredName, Text: GetDocumentText(tool)))
                .Where(x => x.Text.Length > 0).ToArray();
            var descriptions = documents.Select(x => x.Text).Distinct(StringComparer.Ordinal).ToArray();
            var byDescription = new Dictionary<string, float[]>(StringComparer.Ordinal);
            foreach (var batch in descriptions.Chunk(16))
            {
                var embeddings = await provider.EmbedBatchAsync(batch, cancellationToken);
                if (embeddings.Count != batch.Length)
                    throw new InvalidOperationException("Tool embedding provider returned an incomplete batch.");
                for (int i = 0; i < batch.Length; i++)
                    byDescription[batch[i]] = EmbeddingGeneratorResolver.Normalize(embeddings[i].Values);
            }

            vectors = documents.ToDictionary(x => x.RegisteredName, x => byDescription[x.Text], StringComparer.OrdinalIgnoreCase);
            return vectors;
        }
        finally
        {
            indexGate.Release();
        }
    }

    private string GetDocumentText(AgenticRegisteredTool tool) => (documentText?.Invoke(tool) ?? NameAndPurpose(tool)).Trim();

    // Use the MCP name, never a qualified runtime name containing a binding or server label.
    // Put the name first so it is still visible when a long purpose exceeds the model's token limit.
    internal static string NameAndPurpose(AgenticRegisteredTool tool)
    {
        var name = NormalizeToolName(tool.ToolName);
        var purpose = tool.PurposeDescription?.Trim() ?? string.Empty;
        return name.Length == 0 ? purpose : purpose.Length == 0 ? name : $"{name}. {purpose}";
    }

    internal static string NormalizeToolName(string? name) => string.Join(" ", TermsPattern.Matches(name ?? string.Empty)
        .Select(match => match.Value.ToLowerInvariant()));

    private static string[] Terms(string text) => TermsPattern.Matches(text.ToLowerInvariant())
        .Select(m => m.Value).Distinct(StringComparer.Ordinal).ToArray();

    private static bool ContainsName(string query, string name) =>
        name.Length > 0 && Regex.IsMatch(query, @"(?<![\p{L}\p{Nd}_-])" + Regex.Escape(name) + @"(?![\p{L}\p{Nd}_-])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public void Dispose() => indexGate.Dispose();
}
