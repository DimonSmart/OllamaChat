using ChatClient.Domain.Models;

namespace ChatClient.Application.Services;

public sealed record KnowledgeVectorSearchRequest
{
    public required KnowledgeStore Store { get; init; }
    public required ReadOnlyMemory<float> QueryEmbedding { get; init; }
    public required string Query { get; init; }
    public required RagRetrievalStrategy Strategy { get; init; }
    public required int MaxResults { get; init; }
    public double? MinRelevanceScore { get; init; }
}

public sealed record KnowledgeSearchCandidate(RagSearchResult Result, double? LexicalScore);
