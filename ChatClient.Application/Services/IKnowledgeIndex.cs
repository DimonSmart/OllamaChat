using ChatClient.Domain.Models;

namespace ChatClient.Application.Services;

public interface IKnowledgeIndex
{
    Task<KnowledgeStoreIndexConfiguration> ReindexAsync(KnowledgeStore store, bool force, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<KnowledgeSearchCandidate>> SearchAsync(
        KnowledgeVectorSearchRequest request,
        CancellationToken cancellationToken = default);

    Task DeleteStoreAsync(Guid knowledgeStoreId, CancellationToken cancellationToken = default);
}
