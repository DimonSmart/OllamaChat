using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

public class EmbeddingSettings
{
    public const double DefaultOllamaMinRelevanceScore = 0.70;
    public const double DefaultEmbeddedMinRelevanceScore = 0.78;

    [JsonPropertyName("provider")]
    public KnowledgeEmbeddingProvider Provider { get; set; } = KnowledgeEmbeddingProvider.Embedded;

    [JsonPropertyName("embeddedModel")]
    public string EmbeddedModel { get; set; } = "multilingual-e5-small";

    [JsonPropertyName("model")]
    public ServerModelSelection Model { get; set; } = new(null, null);

    [JsonPropertyName("ragMinRelevanceScore")]
    public double RagMinRelevanceScore { get; set; } = DefaultOllamaMinRelevanceScore;

    [JsonPropertyName("embeddedRagMinRelevanceScore")]
    public double EmbeddedRagMinRelevanceScore { get; set; } = DefaultEmbeddedMinRelevanceScore;

    [JsonPropertyName("bgeM3RagMinRelevanceScore")]
    public double BgeM3RagMinRelevanceScore { get; set; } = 0.50;

    public double GetDefaultMinRelevanceScore(KnowledgeEmbeddingProvider provider, string? embeddedModel = null) => provider switch
    {
        KnowledgeEmbeddingProvider.Embedded when string.Equals(embeddedModel, "bge-m3", StringComparison.OrdinalIgnoreCase) => BgeM3RagMinRelevanceScore,
        KnowledgeEmbeddingProvider.Embedded => EmbeddedRagMinRelevanceScore,
        KnowledgeEmbeddingProvider.Ollama => RagMinRelevanceScore,
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };
}
