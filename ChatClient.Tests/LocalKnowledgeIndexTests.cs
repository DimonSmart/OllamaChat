using ChatClient.Api.Services;
using ChatClient.Api.Services.Rag;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Repositories;
using DimonSmart.LocalVectorSearch.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Embeddings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Moq;
using System.Text;

namespace ChatClient.Tests;

public sealed class LocalKnowledgeIndexTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EmbeddedStoreNeedsNoConfiguredOllamaModel()
    {
        var repository = new Mock<IKnowledgeStoreRepository>();
        repository.Setup(x => x.SaveAsync(It.IsAny<KnowledgeStore>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var settings = new Mock<IUserSettingsService>();
        settings.Setup(x => x.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UserSettings());
        var service = new KnowledgeStoreService(repository.Object, Mock.Of<IKnowledgeDocumentStorage>(),
            Mock.Of<IKnowledgeDocumentIngestionService>(), Mock.Of<IAgentTemplateService>(),
            settings.Object, Mock.Of<IKnowledgeIndexBackgroundService>());
        var store = await service.CreateAsync("Local E5", null, Ct);
        Assert.Equal(KnowledgeEmbeddingProvider.Embedded, store.Configuration.Provider);
        Assert.Equal(Guid.Empty, store.Configuration.ServerId);
    }

    [Fact]
    public async Task ResolverUsesEmbeddedProviderAndNormalizesOllamaVectors()
    {
        var serverId = Guid.NewGuid();
        var servers = new Mock<ILlmServerConfigService>(MockBehavior.Strict);
        servers.Setup(x => x.GetByIdAsync(serverId)).ReturnsAsync(new LlmServerConfig { Id = serverId, ServerType = ServerType.Ollama });
        var ollama = new Mock<IOllamaClientService>(MockBehavior.Strict);
        ollama.Setup(x => x.GenerateEmbeddingAsync("query", It.Is<ServerModel>(m => m.ServerId == serverId && m.ModelName == "bge-m3:latest"), It.IsAny<CancellationToken>())).ReturnsAsync([3f, 4f]);
        ollama.Setup(x => x.GenerateEmbeddingAsync("document", It.Is<ServerModel>(m => m.ServerId == serverId && m.ModelName == "bge-m3:latest"), It.IsAny<CancellationToken>())).ReturnsAsync([4f, 3f]);
        using var embedded = new EmbeddedEmbeddingProviderPool(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["KnowledgeEmbeddings:AllowModelDownload"] = "false"
        }).Build());
        var resolver = new EmbeddingGeneratorResolver(servers.Object, ollama.Object, embedded);
        var e5 = Assert.IsType<EmbeddedEmbeddingProvider>(await resolver.ResolveAsync(new KnowledgeStoreIndexConfiguration { Provider = KnowledgeEmbeddingProvider.Embedded }, Ct));
        var bge = Assert.IsType<EmbeddedEmbeddingProvider>(await resolver.ResolveAsync(new KnowledgeStoreIndexConfiguration { Provider = KnowledgeEmbeddingProvider.Embedded, EmbeddedModel = "bge-m3" }, Ct));
        Assert.Same(embedded.Get("multilingual-e5-small"), e5);
        Assert.Same(embedded.Get("bge-m3"), bge);
        Assert.NotSame(e5, bge);
        Assert.Equal(384, e5.ModelProfile.Dimensions);
        Assert.Equal(1024, bge.ModelProfile.Dimensions);
        var external = await resolver.ResolveAsync(new KnowledgeStoreIndexConfiguration { Provider = KnowledgeEmbeddingProvider.Ollama, ServerId = serverId, Model = "bge-m3:latest" }, Ct);
        var vector = await external.EmbedQueryAsync("query", Ct);
        Assert.Equal(new[] { .6f, .8f }, vector.Values);
        var document = Assert.Single(await external.EmbedBatchAsync(["document"], Ct));
        Assert.Equal(new[] { .8f, .6f }, document.Values);
        servers.Verify(x => x.GetByIdAsync(serverId), Times.Once);
    }

    [Fact]
    public async Task ResolverDoesNotUseChatModelAsEmbeddingFallback()
    {
        var serverId = Guid.NewGuid();
        var servers = new Mock<ILlmServerConfigService>();
        servers.Setup(x => x.GetByIdAsync(serverId)).ReturnsAsync(new LlmServerConfig { Id = serverId, ServerType = ServerType.ChatGpt });
        using var embedded = new EmbeddedEmbeddingProviderPool(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["KnowledgeEmbeddings:AllowModelDownload"] = "false"
        }).Build());
        var resolver = new EmbeddingGeneratorResolver(servers.Object, Mock.Of<IOllamaClientService>(), embedded);
        await Assert.ThrowsAsync<NotSupportedException>(() => resolver.ResolveAsync(new KnowledgeStoreIndexConfiguration { ServerId = serverId, Model = "chat" }, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync(new KnowledgeStoreIndexConfiguration(), Ct));
    }

    [Fact]
    public async Task SharedLibraryIndexesCanonicalMarkdownOnlyAndReturnsCosineRelevance()
    {
        await using var fixture = new Fixture();
        var store = await fixture.CreateStoreAsync("Storage");
        var document = await fixture.AddAsync(store, "notes.md", "# Backup\nBackup daily.", "SOURCEFILEONLY");
        await fixture.AddAsync(store, "cats.md", "# Animals\nCats sleep.");
        await fixture.IndexAsync(store);
        var results = await fixture.SearchAsync(store, [1f, 0f], "backup", .7);
        var result = Assert.Single(results).Result;
        Assert.Equal(document.Id, result.DocumentId);
        Assert.Equal("notes.md", result.FileName);
        Assert.Contains("Backup", result.Content);
        Assert.DoesNotContain("SOURCEFILEONLY", result.Content);
        Assert.Equal("Backup", result.Section);
        Assert.Equal(1d, result.Score, 5);
        var raw = await fixture.SearchAsync(store, [1f, 0f], "backup", null);
        Assert.Equal(2, raw.Count);
        Assert.Contains(raw, x => x.Result.FileName == "cats.md" && Math.Abs(x.Result.Score) < .001);
    }

    [Fact]
    public async Task ReadPathNeverCreatesMissingIndexAndDimensionMismatchPreservesIndex()
    {
        await using var fixture = new Fixture();
        var store = await fixture.CreateStoreAsync("Storage");
        await fixture.AddAsync(store, "notes.md", "# Backup\nBackup daily.");
        store.Configuration.Dimensions = 2;
        store.Index.IndexedConfiguration = store.Configuration.Clone();
        var path = fixture.IndexPath(store);
        Assert.Empty(await fixture.SearchAsync(store, [1f, 0f], "backup", null));
        Assert.False(File.Exists(path));

        await fixture.IndexAsync(store);
        var before = File.GetLastWriteTimeUtc(path);
        var beforeBytes = await File.ReadAllBytesAsync(path, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.SearchAsync(store, [1f, 0f, 0f], "backup", null));
        Assert.Equal(before, File.GetLastWriteTimeUtc(path));
        Assert.Single(await fixture.SearchAsync(store, [1f, 0f], "backup", null));
        Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(path, Ct));
    }

    [Fact]
    public async Task IncrementalReindexAndDeletionAreStoreScoped()
    {
        await using var fixture = new Fixture();
        var first = await fixture.CreateStoreAsync("First");
        var second = await fixture.CreateStoreAsync("Second");
        var changed = await fixture.AddAsync(first, "change.md", "# Backup\nBackup daily.");
        await fixture.AddAsync(first, "unchanged.md", "# Animals\nCats sleep.");
        await fixture.AddAsync(second, "other.md", "# Private\nOther store.");
        await fixture.IndexAsync(first);
        await fixture.IndexAsync(second);
        fixture.Provider.Documents.Clear();
        await fixture.ReplaceAsync(first, changed, "# Backup\nBackup weekly.");
        await fixture.IndexAsync(first, force: false);
        Assert.Contains(fixture.Provider.Documents, x => x.Contains("weekly"));
        Assert.DoesNotContain(fixture.Provider.Documents, x => x.Contains("Cats sleep") || x.Contains("Other store"));
        Assert.Contains(await fixture.SearchAsync(first, [1f, 0f], "backup", null), x => x.Result.Content.Contains("weekly"));
        first.Documents.Remove(changed);
        await fixture.Storage.DeleteAsync(first.Id, changed.Id, Ct);
        await fixture.IndexAsync(first, force: false);
        Assert.DoesNotContain(await fixture.SearchAsync(first, [1f, 0f], "backup", null), x => x.Result.DocumentId == changed.Id);
        await fixture.Index.DeleteStoreAsync(first.Id, Ct);
        Assert.False(File.Exists(fixture.IndexPath(first)));
        Assert.True(File.Exists(fixture.IndexPath(second)));
        Assert.Single(await fixture.SearchAsync(second, [1f, 0f], "backup", null));
    }

    [Fact]
    public async Task HybridUsesLibraryLexicalBranchAndRespectsAttachmentAndGlobalLimit()
    {
        await using var fixture = new Fixture();
        var first = await fixture.CreateStoreAsync("First");
        var second = await fixture.CreateStoreAsync("Second");
        var other = await fixture.CreateStoreAsync("Unattached");
        second.Configuration.ServerId = first.Configuration.ServerId;
        await fixture.AddAsync(first, "exact.md", "# Animals\nCats specialidentifier.");
        await fixture.AddAsync(second, "relevant.md", "# Backup\nBackup daily.");
        await fixture.AddAsync(other, "secret.md", "# Backup\nBackup forbidden.");
        await fixture.IndexAsync(first);
        await fixture.IndexAsync(second);
        await fixture.IndexAsync(other);
        var stores = new Mock<IKnowledgeStoreService>();
        stores.Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([first, second, other]);
        var service = new KnowledgeSearchService(stores.Object, Mock.Of<IUserSettingsService>(), fixture.Resolver, fixture.Index);
        fixture.Provider.QueryCount = 0;
        var response = await service.SearchAsync(new KnowledgeSearchRequest
        {
            KnowledgeStoreIds = [first.Id, second.Id],
            Query = "specialidentifier",
            Strategy = RagRetrievalStrategy.Hybrid,
            MaxResults = 2,
            MinVectorRelevanceScore = .7
        }, Ct);
        Assert.Equal(1, fixture.Provider.QueryCount);
        Assert.Equal(2, response.Results.Count);
        Assert.Contains(response.Results, x => x.FileName == "exact.md" && x.TextRank is not null);
        Assert.Contains(response.Results, x => x.FileName == "relevant.md" && x.VectorScore == 1d);
        Assert.DoesNotContain(response.Results, x => x.KnowledgeStoreId == other.Id);
        var vector = await service.SearchAsync(new KnowledgeSearchRequest
        {
            KnowledgeStoreIds = [first.Id, second.Id],
            Query = "specialidentifier",
            Strategy = RagRetrievalStrategy.Vector,
            MaxResults = 1,
            MinVectorRelevanceScore = .7,
            MaxRetrievedContextTokens = 1
        }, Ct);
        Assert.Equal("relevant.md", Assert.Single(vector.Results).FileName);
        Assert.True(vector.Results[0].IsTruncated);
    }

    [Fact]
    public async Task DefaultThresholdIsSelectedPerStoreProviderAndExplicitProfilesOverrideIt()
    {
        await using var fixture = new Fixture();
        var e5 = await fixture.CreateStoreAsync("E5");
        e5.Configuration.Provider = KnowledgeEmbeddingProvider.Embedded;
        var bge = await fixture.CreateStoreAsync("BGE");
        bge.Configuration.Provider = KnowledgeEmbeddingProvider.Embedded;
        bge.Configuration.EmbeddedModel = "bge-m3";
        var ollama = await fixture.CreateStoreAsync("Ollama");

        foreach (var store in new[] { e5, bge, ollama })
        {
            store.Documents.Add(new KnowledgeDocument { FileName = "notes.md" });
            store.Index.IndexedConfiguration = store.Configuration.Clone();
            store.Index.State = KnowledgeStoreIndexState.Ready;
        }

        var stores = new Mock<IKnowledgeStoreService>();
        stores.Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([e5, bge, ollama]);
        var settings = new Mock<IUserSettingsService>(MockBehavior.Strict);
        settings.Setup(x => x.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UserSettings());
        var thresholds = new Dictionary<Guid, double?>();
        var index = new Mock<IKnowledgeIndex>();
        index.Setup(x => x.SearchAsync(It.IsAny<KnowledgeVectorSearchRequest>(), It.IsAny<CancellationToken>()))
            .Callback<KnowledgeVectorSearchRequest, CancellationToken>((request, _) => thresholds[request.Store.Id] = request.MinRelevanceScore)
            .ReturnsAsync([]);
        var service = new KnowledgeSearchService(stores.Object, settings.Object, fixture.Resolver, index.Object);
        var request = new KnowledgeSearchRequest
        {
            KnowledgeStoreIds = [e5.Id, bge.Id, ollama.Id],
            Query = "question",
            Strategy = RagRetrievalStrategy.Vector,
            UseApplicationDefaultThreshold = true
        };
        await service.SearchAsync(request, Ct);
        Assert.Equal(.78, thresholds[e5.Id]);
        Assert.Equal(.50, thresholds[bge.Id]);
        Assert.Equal(.70, thresholds[ollama.Id]);
        Assert.Equal(3, fixture.Provider.QueryCount);

        await service.SearchAsync(request with { UseApplicationDefaultThreshold = false, MinVectorRelevanceScore = .85 }, Ct);
        Assert.All(thresholds.Values, threshold => Assert.Equal(.85, threshold));
        await service.SearchAsync(request with { UseApplicationDefaultThreshold = false, MinVectorRelevanceScore = null }, Ct);
        Assert.All(thresholds.Values, Assert.Null);
        settings.Verify(x => x.GetSettingsAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AModelChangeWithTheSameDimensionCannotReadTheOldIndex()
    {
        await using var fixture = new Fixture();
        var store = await fixture.CreateStoreAsync("Storage");
        await fixture.AddAsync(store, "notes.md", "# Backup\nBackup daily.");
        await fixture.IndexAsync(store);
        var path = fixture.IndexPath(store);
        var before = await File.ReadAllBytesAsync(path, Ct);
        store.Configuration.Model = "another-model";
        store.Index.IndexedConfiguration = store.Configuration.Clone();
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.SearchAsync(store, [1f, 0f], "backup", null));
        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));

        await fixture.IndexAsync(store, force: true);
        Assert.Single(await fixture.SearchAsync(store, [1f, 0f], "backup", null));
    }

    public static bool ModelCached => Environment.GetEnvironmentVariable("OLLAMA_TEST_EMBEDDED_MODEL_CACHE") is { Length: > 0 };

    [Fact(Skip = "Requires an explicitly prepared E5 model.", SkipUnless = nameof(ModelCached))]
    public async Task RealEmbeddedModelSearchesEnglishMarkdownWithRussianQueryWithoutOllama()
    {
        using var provider = new EmbeddedEmbeddingProvider(Environment.GetEnvironmentVariable("OLLAMA_TEST_EMBEDDED_MODEL_CACHE"), allowDownload: false);
        await using var fixture = new Fixture(provider);
        var store = await fixture.CreateStoreAsync("E5");
        store.Configuration.Provider = KnowledgeEmbeddingProvider.Embedded;
        await fixture.AddAsync(store, "backup.md", "# Database backup\nSchedule automatic backups of the database to external storage.");
        await fixture.AddAsync(store, "cat.md", "# Cats\nThe cat sleeps beside a sunny window.");
        await fixture.IndexAsync(store);
        var query = await provider.EmbedQueryAsync("Как настроить резервное копирование базы данных?", Ct);
        var matches = await fixture.SearchAsync(store, query.Values, "backup", null);
        Assert.Equal("backup.md", matches.OrderByDescending(x => x.Result.Score).First().Result.FileName);
        Assert.Equal(384, store.Configuration.Dimensions);

        var stores = new Mock<IKnowledgeStoreService>();
        stores.Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([store]);
        var settings = new Mock<IUserSettingsService>();
        settings.Setup(x => x.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UserSettings());
        var search = new KnowledgeSearchService(stores.Object, settings.Object, fixture.Resolver, fixture.Index);
        var filtered = await search.SearchAsync(new KnowledgeSearchRequest
        {
            KnowledgeStoreIds = [store.Id],
            Query = "Как настроить резервное копирование базы данных?",
            Strategy = RagRetrievalStrategy.Vector,
            UseApplicationDefaultThreshold = true
        }, Ct);
        Assert.Equal("backup.md", Assert.Single(filtered.Results).FileName);
    }

    public static bool BgeCached => Environment.GetEnvironmentVariable("OLLAMA_TEST_BGE_MODEL_CACHE") is { Length: > 0 };

    [Fact(Skip = "Requires an explicitly prepared BGE-M3 model.", SkipUnless = nameof(BgeCached))]
    public async Task RealBgeModelIndexesAndFiltersMultilingualDocuments()
    {
        using var provider = EmbeddedEmbeddingProvider.Create("bge-m3",
            Environment.GetEnvironmentVariable("OLLAMA_TEST_BGE_MODEL_CACHE"), allowDownload: false);
        await using var fixture = new Fixture(provider);
        var store = await fixture.CreateStoreAsync("BGE");
        store.Configuration.Provider = KnowledgeEmbeddingProvider.Embedded;
        store.Configuration.EmbeddedModel = "bge-m3";
        await fixture.AddAsync(store, "backup.md", "# Database backup\nSchedule automatic backups of the database to external storage.");
        await fixture.AddAsync(store, "cat.md", "# Cats\nThe cat sleeps beside a sunny window.");
        await fixture.IndexAsync(store);
        var query = await provider.EmbedQueryAsync("Как настроить резервное копирование базы данных?", Ct);
        var matches = await fixture.SearchAsync(store, query.Values, "backup", null);
        Assert.Equal("backup.md", matches.OrderByDescending(x => x.Result.Score).First().Result.FileName);
        Assert.Equal(1024, store.Configuration.Dimensions);

        var stores = new Mock<IKnowledgeStoreService>();
        stores.Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([store]);
        var settings = new Mock<IUserSettingsService>();
        settings.Setup(x => x.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UserSettings());
        var search = new KnowledgeSearchService(stores.Object, settings.Object, fixture.Resolver, fixture.Index);
        var filtered = await search.SearchAsync(new KnowledgeSearchRequest
        {
            KnowledgeStoreIds = [store.Id],
            Query = "Как настроить резервное копирование базы данных?",
            Strategy = RagRetrievalStrategy.Vector,
            UseApplicationDefaultThreshold = true
        }, Ct);
        Assert.True(filtered.Results.Count == 1, "Expected one relevant result. Raw scores: " +
            string.Join(", ", matches.Select(candidate => $"{candidate.Result.FileName}={candidate.Result.Score:F4}")));
        Assert.Equal("backup.md", Assert.Single(filtered.Results).FileName);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "OllamaChatTests", Guid.NewGuid().ToString("N"));
        public FakeProvider Provider { get; } = new();
        public IKnowledgeEmbeddingProviderResolver Resolver { get; }
        public KnowledgeDocumentStorage Storage { get; }
        public LocalKnowledgeIndex Index { get; }

        public Fixture(IEmbeddingProvider? provider = null)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["KnowledgeStores:DocumentsPath"] = _directory
            }).Build();
            Storage = new KnowledgeDocumentStorage(configuration);
            Resolver = new FakeResolver(provider ?? Provider);
            Index = new LocalKnowledgeIndex(configuration, Resolver, new KnowledgeIndexProgressTracker());
        }

        public Task<KnowledgeStore> CreateStoreAsync(string name) => Task.FromResult(new KnowledgeStore
        {
            Name = name,
            Configuration = new KnowledgeStoreIndexConfiguration { ServerId = Guid.NewGuid(), Model = "fake", MaxChunkBytes = 1600 }
        });

        public async Task<KnowledgeDocument> AddAsync(KnowledgeStore store, string name, string markdown, string? source = null)
        {
            var document = new KnowledgeDocument { FileName = name, SourceHash = Guid.NewGuid().ToString() };
            store.Documents.Add(document);
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(source ?? markdown));
            await Storage.WriteAsync(store.Id, document.Id, document.FileName, stream, markdown, Ct);
            return document;
        }

        public async Task ReplaceAsync(KnowledgeStore store, KnowledgeDocument document, string markdown)
        {
            document.SourceHash = Guid.NewGuid().ToString();
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(markdown));
            await Storage.WriteAsync(store.Id, document.Id, document.FileName, stream, markdown, Ct);
        }

        public async Task IndexAsync(KnowledgeStore store, bool force = true)
        {
            store.Configuration = await Index.ReindexAsync(store, force, Ct);
            store.Index.IndexedConfiguration = store.Configuration.Clone();
            store.Index.State = KnowledgeStoreIndexState.Ready;
        }

        public Task<IReadOnlyList<KnowledgeSearchCandidate>> SearchAsync(KnowledgeStore store, float[] query, string text, double? threshold) =>
            Index.SearchAsync(new KnowledgeVectorSearchRequest
            {
                Store = store,
                QueryEmbedding = query,
                Query = text,
                Strategy = RagRetrievalStrategy.Vector,
                MaxResults = 10,
                MinRelevanceScore = threshold
            }, Ct);

        public string IndexPath(KnowledgeStore store) => Path.Combine(_directory, store.Id.ToString("N"), "local-vector-search.sqlite");

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeResolver(IEmbeddingProvider provider) : IKnowledgeEmbeddingProviderResolver
    {
        public Task<IEmbeddingProvider> ResolveAsync(KnowledgeStoreIndexConfiguration configuration, CancellationToken cancellationToken = default)
            => Task.FromResult(provider);
    }

    private sealed class FakeProvider : IEmbeddingProvider
    {
        public List<string> Documents { get; } = [];
        public int QueryCount { get; set; }
        public Task<IReadOnlyList<EmbeddingVector>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            Documents.AddRange(texts);
            return Task.FromResult<IReadOnlyList<EmbeddingVector>>(texts.Select(x =>
                new EmbeddingVector(x.Contains("Cats", StringComparison.OrdinalIgnoreCase) ? [0f, 1f] : [1f, 0f])).ToList());
        }
        public Task<EmbeddingVector> EmbedQueryAsync(string text, CancellationToken cancellationToken)
        {
            QueryCount++;
            return Task.FromResult(new EmbeddingVector([1f, 0f]));
        }
    }
}
