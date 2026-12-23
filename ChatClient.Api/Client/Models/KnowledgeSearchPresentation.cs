using ChatClient.Domain.Models;

namespace ChatClient.Api.Client.Models;

public static class KnowledgeSearchPresentation
{
    // Keep diagnostic readiness consistent with the search service. An index for a
    // different configuration is never used, even if its status still says Ready.
    public static string? UnavailableReason(KnowledgeStore? store) => store switch
    {
        null => "Choose a knowledge store to test search.",
        { Documents.Count: 0 } => "Upload documents before testing search.",
        { Index.State: KnowledgeStoreIndexState.Indexing } => "Indexing is in progress. Test search when it finishes.",
        { Index.State: KnowledgeStoreIndexState.Failed } => "Indexing failed. Resolve the index error and reindex before testing search.",
        { Index.State: KnowledgeStoreIndexState.Ready } when store.Index.IndexedConfiguration?.Equals(store.Configuration) == true => null,
        _ => "The index is not ready. Index the documents with the current configuration before testing search."
    };

    public static KnowledgeSearchRequest CreateDiagnosticRequest(Guid storeId, string query) => new()
    {
        KnowledgeStoreIds = [storeId],
        Query = query.Trim(),
        MaxResults = 5,
        Strategy = RagRetrievalStrategy.Vector,
        MinVectorRelevanceScore = null,
        UseApplicationDefaultThreshold = false,
        AdjacentChunkCount = 0,
        MaxRetrievedContextTokens = null
    };
}
