namespace ChatClient.Application.Services;

public interface IKnowledgeIndexBackgroundService
{
    void RequestRebuild();
    Task DeleteStoreIndexAsync(Guid storeId, CancellationToken cancellationToken = default);
}
