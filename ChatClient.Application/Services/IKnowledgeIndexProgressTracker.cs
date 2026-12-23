namespace ChatClient.Application.Services;

public sealed record KnowledgeDocumentIndexProgress(Guid StoreId, Guid DocumentId, bool Completed);

public interface IKnowledgeIndexProgressTracker
{
    KnowledgeDocumentIndexProgress? Get(Guid storeId, Guid documentId);
    void Begin(Guid storeId, Guid documentId);
    void Complete(Guid storeId, Guid documentId);
    void ClearStore(Guid storeId);
}
