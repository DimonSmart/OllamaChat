using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Repositories;
using DimonSmart.LocalVectorSearch;
using DimonSmart.LocalVectorSearch.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Configuration;
using DimonSmart.LocalVectorSearchMcp.Core.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Markdown;
using DimonSmart.LocalVectorSearchMcp.Core.KnowledgeBases;
using DimonSmart.LocalVectorSearchMcp.Core.Reindexing;
using DimonSmart.LocalVectorSearchMcp.Core.Search;
using DimonSmart.LocalVectorSearchMcp.Core.Storage;
using DimonSmart.LocalVectorSearchMcp.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;

namespace ChatClient.Api.Services.Rag;

/// <summary>Adapter over the shared Markdown indexing and retrieval library. Only store metadata and policy belong to OllamaChat.</summary>
public sealed class LocalKnowledgeIndex(
    IConfiguration configuration,
    IKnowledgeEmbeddingProviderResolver embeddings,
    IKnowledgeIndexProgressTracker progress) : IKnowledgeIndex
{
    private readonly string _root = KnowledgeDocumentStorage.GetRoot(configuration);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    public async Task<KnowledgeStoreIndexConfiguration> ReindexAsync(KnowledgeStore store, bool force, CancellationToken cancellationToken = default)
    {
        var gate = _gates.GetOrAdd(store.Id, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var indexed = store.Configuration.Clone();
            var provider = await embeddings.ResolveAsync(indexed, cancellationToken);
            // The library requires the dimension before creating a vector table.
            if (indexed.Provider == KnowledgeEmbeddingProvider.Embedded)
                indexed.Dimensions = EmbeddedEmbeddingProvider.ProfileFor(indexed.EmbeddedModel).Dimensions;
            else if (force || indexed.Dimensions <= 0)
                indexed.Dimensions = (await provider.EmbedBatchAsync(["embedding dimension"], cancellationToken)).Single().Values.Length;
            if (indexed.Dimensions <= 0)
                throw new InvalidOperationException("The embedding provider returned an empty vector.");

            var options = BuildOptions(store, indexed);
            foreach (var path in options.Include)
                if (!File.Exists(Path.Combine(options.Root, path)))
                    throw new InvalidOperationException("A Knowledge Store document is missing its canonical Markdown.");

            await using var library = KnowledgeBase.Open(options, provider);
            var reporter = new InlineProgress(p =>
            {
                if (p.CurrentPath is not { } path || !TryDocumentId(path, out var documentId))
                    return;
                // The shared indexer reports the same path before and after each file.
                if (progress.Get(store.Id, documentId) is null)
                    progress.Begin(store.Id, documentId);
                else
                    progress.Complete(store.Id, documentId);
            });
            var result = await library.ReindexAsync(
                new ReindexRequest(force ? ReindexScope.All : ReindexScope.Changed, force),
                cancellationToken, reporter);
            if (result.Warning is not null)
                throw new InvalidOperationException(result.Warning);
            if (result.IndexedFiles + result.SkippedFiles != store.Documents.Count)
                throw new InvalidOperationException("Not all Knowledge Store documents were indexed.");
            return indexed;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<KnowledgeSearchCandidate>> SearchAsync(
        KnowledgeVectorSearchRequest request, CancellationToken cancellationToken = default)
    {
        var store = request.Store;
        var indexed = store.Index.IndexedConfiguration
            ?? throw new InvalidOperationException("Knowledge Store is not indexed.");
        if (indexed.Dimensions != request.QueryEmbedding.Length)
            throw new InvalidOperationException("Embedding dimension changed. Reindex the Knowledge Store.");

        var gate = _gates.GetOrAdd(store.Id, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var options = BuildOptions(store, indexed);
            // Never call KnowledgeBase.Open/RetrieveAsync or a schema initializer on the read path:
            // those can create or upgrade a derived database.
            if (!File.Exists(options.IndexPath) || !Directory.Exists(options.Root))
                return [];
            var config = new LocalVectorSearchMcpConfig
            {
                KnowledgeBase = new KnowledgeBaseConfig { Root = options.Root, Include = options.Include },
                Storage = new StorageConfig { Path = options.IndexPath },
                Embedding = new EmbeddingConfig
                {
                    Provider = "custom",
                    Model = options.Embedding!.ModelIdentity,
                    Dimensions = indexed.Dimensions
                },
                Chunking = options.Chunking
            };
            // Use the library's lower-level read services rather than its rank-only public response.
            // No embedding provider or schema initializer is needed here; the query vector was produced once by the caller.
            var factory = new SqliteConnectionFactory(config);
            var schema = new SqliteSchemaInitializer(factory, config);
            var manifest = new SqliteIndexManifestService(factory, config, schema);
            try
            {
                if (!await manifest.HasManifestAsync(cancellationToken) ||
                    !(await manifest.CheckCompatibilityAsync(cancellationToken)).IsCompatible)
                    throw new InvalidOperationException("Knowledge Store index is incompatible. Reindex the Knowledge Store.");
            }
            catch (SqliteException ex)
            {
                throw new InvalidOperationException("Knowledge Store index cannot be read. Reindex the Knowledge Store.", ex);
            }

            var scope = new SearchPathScope(options.Include, []);
            var vectorSearch = new SqliteVectorIndexService(factory);
            var chunkReader = new SqliteSearchIndexReader(factory);
            var query = new EmbeddingVector(EmbeddingGeneratorResolver.Normalize(request.QueryEmbedding));
            var nearest = await vectorSearch.SearchAsync(query, request.MaxResults, scope, cancellationToken);

            // sqlite-vec's default metric is Euclidean distance. Every stored vector and the query
            // are unit-normalized, therefore cosine similarity is exactly 1 - distance² / 2.
            var vectorScores = nearest.Select(x => (x.ChunkId, Score: Math.Clamp(1d - x.Distance * x.Distance / 2d, -1d, 1d)))
                .Where(x => request.MinRelevanceScore is null || x.Score >= request.MinRelevanceScore)
                .ToDictionary(x => x.ChunkId, x => x.Score);
            IReadOnlyList<LexicalSearchResult> lexical = request.Strategy == RagRetrievalStrategy.Hybrid
                ? await new SqliteFullTextSearchService(factory)
                    .SearchAsync(request.Query, request.MaxResults, scope, cancellationToken)
                : [];
            var lexicalScores = lexical.ToDictionary(x => x.ChunkId, x => x.Score);
            var ids = vectorScores.Keys.Concat(lexicalScores.Keys).Distinct().ToList();
            var chunks = await chunkReader.GetChunksAsync(ids, cancellationToken);
            var documents = store.Documents.ToDictionary(x => x.Id);
            var results = new List<KnowledgeSearchCandidate>();
            foreach (var chunk in chunks.OrderBy(x => x.ChunkId))
            {
                if (!TryDocumentId(chunk.Path, out var documentId) || !documents.TryGetValue(documentId, out var document))
                    continue;
                var score = vectorScores.TryGetValue(chunk.ChunkId, out var vectorScore) ? vectorScore : (double?)null;
                var lexicalScore = lexicalScores.TryGetValue(chunk.ChunkId, out var textScore) ? textScore : (double?)null;
                results.Add(new KnowledgeSearchCandidate(new RagSearchResult
                {
                    KnowledgeStoreId = store.Id,
                    KnowledgeStoreName = store.Name,
                    DocumentId = documentId,
                    FileName = document.FileName,
                    Section = chunk.HeadingPath,
                    Content = chunk.Text,
                    Score = score ?? 0,
                    VectorScore = score
                }, lexicalScore));
            }
            return results;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task DeleteStoreAsync(Guid knowledgeStoreId, CancellationToken cancellationToken = default)
    {
        var gate = _gates.GetOrAdd(knowledgeStoreId, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var path = IndexPath(knowledgeStoreId);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            SqliteConnection.ClearPool(connection);
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                if (File.Exists(file))
                    File.Delete(file);
        }
        finally
        {
            gate.Release();
        }
    }

    private KnowledgeBaseOptions BuildOptions(KnowledgeStore store, KnowledgeStoreIndexConfiguration indexed) =>
        new(Path.Combine(_root, store.Id.ToString("N")), IndexPath(store.Id))
        {
            Include = store.Documents.Select(x => $"documents/{x.Id:N}/content.md").ToArray(),
            Embedding = indexed.Provider == KnowledgeEmbeddingProvider.Embedded
                ? EmbeddedEmbeddingProvider.ProfileFor(indexed.EmbeddedModel)
                : new EmbeddingProfile($"ollama:{indexed.ServerId:N}:{indexed.Model}:unit-v1", indexed.Dimensions),
            Chunking = new ChunkingConfig { MaxChunkBytes = indexed.MaxChunkBytes, MaxElements = indexed.MaxChunkElements }
        };

    private string IndexPath(Guid id) => Path.Combine(_root, id.ToString("N"), "local-vector-search.sqlite");

    private static bool TryDocumentId(string path, out Guid id)
    {
        var parts = path.Split('/');
        id = default;
        return parts.Length == 3 && parts[0] == "documents" && parts[2] == "content.md" && Guid.TryParseExact(parts[1], "N", out id);
    }

    private sealed class InlineProgress(Action<ReindexProgress> report) : IProgress<ReindexProgress>
    {
        public void Report(ReindexProgress value) => report(value);
    }
}
