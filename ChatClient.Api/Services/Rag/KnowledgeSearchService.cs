using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using HybridRanker = DimonSmart.LocalVectorSearchMcp.Core.Search.HybridRanker;
using Microsoft.ML.Tokenizers;

namespace ChatClient.Api.Services.Rag;

public sealed class KnowledgeSearchService(
    IKnowledgeStoreService stores,
    IUserSettingsService settings,
    IKnowledgeEmbeddingProviderResolver embeddings,
    IKnowledgeIndex knowledgeIndex) : IKnowledgeSearchService
{
    private static readonly Lazy<Tokenizer> Tokenizer = new(() => TiktokenTokenizer.CreateForEncoding("cl100k_base", null, null));

    public async Task<bool> HasReadyContentAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
        => (await stores.GetAllAsync(cancellationToken)).Any(IsRetrievable(ids));

    public async Task<RagSearchResponse> SearchAsync(KnowledgeSearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Strategy))
            throw new ArgumentException("Invalid retrieval strategy.", nameof(request));
        if (request.MaxResults is < 1 or > 50)
            throw new ArgumentException("Maximum results must be between 1 and 50.", nameof(request));
        if (request.AdjacentChunkCount is < 0 or > 3)
            throw new ArgumentException("Adjacent chunk count must be between 0 and 3.", nameof(request));
        if (request.MaxRetrievedContextTokens is <= 0)
            throw new ArgumentException("Context token budget must be positive when specified.", nameof(request));
        var selected = (await stores.GetAllAsync(cancellationToken)).Where(IsRetrievable(request.KnowledgeStoreIds))
            .OrderBy(x => x.Id).ToList();
        if (selected.Count == 0 || string.IsNullOrWhiteSpace(request.Query))
            return new RagSearchResponse();

        var defaults = request.UseApplicationDefaultThreshold
            ? (await settings.GetSettingsAsync(cancellationToken)).Embedding
            : null;
        var query = request.Query.Trim();
        var candidates = new List<KnowledgeSearchCandidate>();
        foreach (var group in selected.GroupBy(x => ProviderKey(x.Index.IndexedConfiguration!)))
        {
            var profile = group.First().Index.IndexedConfiguration!;
            var threshold = defaults is null
                ? request.MinVectorRelevanceScore
                : defaults.GetDefaultMinRelevanceScore(profile.Provider, profile.EmbeddedModel);
            var provider = await embeddings.ResolveAsync(profile, cancellationToken);
            var embedding = await provider.EmbedQueryAsync(query, cancellationToken);
            foreach (var store in group)
                candidates.AddRange(await knowledgeIndex.SearchAsync(new KnowledgeVectorSearchRequest
                {
                    Store = store,
                    QueryEmbedding = embedding.Values,
                    Query = query,
                    Strategy = request.Strategy,
                    MaxResults = request.Strategy == RagRetrievalStrategy.Hybrid ? 50 : request.MaxResults,
                    MinRelevanceScore = threshold
                }, cancellationToken));
        }

        // Rank all attached stores together. The library's rank-only public scores are never
        // used as cosine similarity. Hybrid fusion uses the library's RRF implementation.
        var numbered = candidates.Select((candidate, id) => (Candidate: candidate, Id: (long)id)).ToList();
        var vector = numbered.Where(x => x.Candidate.Result.VectorScore is not null)
            .OrderByDescending(x => x.Candidate.Result.VectorScore).ToList();
        var lexical = numbered.Where(x => x.Candidate.LexicalScore is not null)
            .OrderBy(x => x.Candidate.LexicalScore).ToList();

        for (var i = 0; i < vector.Count; i++)
            vector[i].Candidate.Result.VectorRank = i + 1;
        for (var i = 0; i < lexical.Count; i++)
            lexical[i].Candidate.Result.TextRank = i + 1;

        IEnumerable<RagSearchResult> ordered;
        if (request.Strategy == RagRetrievalStrategy.Vector)
        {
            ordered = vector.Select(x => x.Candidate.Result);
        }
        else
        {
            var fused = HybridRanker.Fuse(vector.Select(x => x.Id), lexical.Select(x => x.Id), 60, numbered.Count);
            ordered = fused.Select(x =>
            {
                var result = numbered[(int)x.ChunkId].Candidate.Result;
                result.Score = x.Score;
                return result;
            });
        }
        var results = ApplyBudget(ordered.Take(request.MaxResults), request.MaxRetrievedContextTokens);
        return new RagSearchResponse { Total = results.Count, Results = results };
    }

    private static (KnowledgeEmbeddingProvider Provider, Guid ServerId, string Model) ProviderKey(KnowledgeStoreIndexConfiguration config)
        => config.Provider == KnowledgeEmbeddingProvider.Embedded
            ? (config.Provider, Guid.Empty, config.EmbeddedModel.ToLowerInvariant())
            : (config.Provider, config.ServerId, config.Model);

    private static List<RagSearchResult> ApplyBudget(IEnumerable<RagSearchResult> ordered, int? budget)
    {
        if (budget is null)
            return ordered.ToList();
        var tokenizer = Tokenizer.Value;
        var remaining = budget.Value;
        var results = new List<RagSearchResult>();
        foreach (var result in ordered)
        {
            if (remaining <= 0)
                break;
            var count = tokenizer.CountTokens(result.Content);
            if (count > remaining)
            {
                var index = tokenizer.GetIndexByTokenCount(result.Content, remaining, out _, out _);
                result.Content = result.Content[..index];
                result.IsTruncated = true;
                if (result.Content.Length == 0)
                    break;
            }
            remaining -= tokenizer.CountTokens(result.Content);
            results.Add(result);
        }
        return results;
    }

    private static Func<KnowledgeStore, bool> IsRetrievable(IReadOnlyCollection<Guid> ids) => store =>
        ids.Contains(store.Id) && store.Documents.Count > 0 &&
        store.Index.State == KnowledgeStoreIndexState.Ready &&
        store.Index.IndexedConfiguration?.Equals(store.Configuration) == true;
}
