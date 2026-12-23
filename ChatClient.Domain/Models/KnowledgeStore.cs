using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

public sealed class KnowledgeStore
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public KnowledgeStoreIndexConfiguration Configuration { get; set; } = new();
    public KnowledgeStoreIndexMetadata Index { get; set; } = new();
    public List<KnowledgeDocument> Documents { get; set; } = [];
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KnowledgeEmbeddingProvider { Ollama, Embedded }

public sealed class KnowledgeStoreIndexConfiguration : IEquatable<KnowledgeStoreIndexConfiguration>
{
    public const string CurrentIngestionVersion = "local-vector-search-v1";
    public KnowledgeEmbeddingProvider Provider { get; set; }
    public string EmbeddedModel { get; set; } = "multilingual-e5-small";
    public Guid ServerId { get; set; }
    public string Model { get; set; } = string.Empty;
    public int Dimensions { get; set; }
    public int MaxChunkBytes { get; set; } = 1600;
    public int MaxChunkElements { get; set; } = 20;
    public string IngestionVersion { get; set; } = CurrentIngestionVersion;

    public bool Equals(KnowledgeStoreIndexConfiguration? other) => other is not null &&
        Provider == other.Provider && EmbeddedModel == other.EmbeddedModel && ServerId == other.ServerId && Model == other.Model && Dimensions == other.Dimensions &&
        MaxChunkBytes == other.MaxChunkBytes && MaxChunkElements == other.MaxChunkElements &&
        IngestionVersion == other.IngestionVersion;
    public override bool Equals(object? obj) => Equals(obj as KnowledgeStoreIndexConfiguration);
    public override int GetHashCode() => HashCode.Combine(Provider, EmbeddedModel, ServerId, Model, Dimensions, MaxChunkBytes, MaxChunkElements, IngestionVersion);
    public KnowledgeStoreIndexConfiguration Clone() => (KnowledgeStoreIndexConfiguration)MemberwiseClone();
}

public enum KnowledgeStoreIndexState { NotIndexed, Indexing, Ready, Outdated, Failed }

public sealed class KnowledgeStoreIndexMetadata
{
    public KnowledgeStoreIndexState State { get; set; } = KnowledgeStoreIndexState.NotIndexed;
    public bool ForceRebuild { get; set; }
    public KnowledgeStoreIndexConfiguration? IndexedConfiguration { get; set; }
    public string? LastError { get; set; }
    public DateTime? CompletedUtc { get; set; }
}

public sealed class KnowledgeDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FileName { get; set; } = string.Empty;
    public string SourceHash { get; set; } = string.Empty;
    public string? IndexedSourceHash { get; set; }
    public string? ContentType { get; set; }
    public long Size { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
