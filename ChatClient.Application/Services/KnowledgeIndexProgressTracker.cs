using System.Collections.Concurrent;

namespace ChatClient.Application.Services;

public sealed class KnowledgeIndexProgressTracker : IKnowledgeIndexProgressTracker
{
    private readonly ConcurrentDictionary<(Guid StoreId, Guid DocumentId), KnowledgeDocumentIndexProgress> _progress = new();

    public KnowledgeDocumentIndexProgress? Get(Guid storeId, Guid documentId) =>
        _progress.GetValueOrDefault((storeId, documentId));

    public void Begin(Guid storeId, Guid documentId) =>
        _progress[(storeId, documentId)] = new(storeId, documentId, false);

    public void Complete(Guid storeId, Guid documentId) =>
        _progress[(storeId, documentId)] = new(storeId, documentId, true);

    public void ClearStore(Guid storeId)
    {
        foreach (var entry in _progress.Where(entry => entry.Key.StoreId == storeId))
            _progress.TryRemove(entry.Key, out _);
    }
}
