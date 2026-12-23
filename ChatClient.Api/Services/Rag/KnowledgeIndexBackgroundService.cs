using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services.Rag;

public sealed class KnowledgeIndexBackgroundService(IServiceScopeFactory scopes, ILogger<KnowledgeIndexBackgroundService> logger, IKnowledgeIndexProgressTracker progress) : BackgroundService, IKnowledgeIndexBackgroundService
{
    private readonly SemaphoreSlim _signal = new(0, 1);
    private bool _isFirstRebuild = true;

    public void RequestRebuild()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // A rebuild is already queued.
        }
    }

    public async Task DeleteStoreIndexAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKnowledgeIndex>().DeleteStoreAsync(id, cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        RequestRebuild();
        while (!cancellationToken.IsCancellationRequested)
        {
            await _signal.WaitAsync(cancellationToken);
            await RebuildAsync(cancellationToken);
        }
    }

    private async Task RebuildAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var stores = scope.ServiceProvider.GetRequiredService<IKnowledgeStoreService>();
        var knowledgeIndex = scope.ServiceProvider.GetRequiredService<IKnowledgeIndex>();
        var allStores = await stores.GetAllAsync(cancellationToken);
        if (_isFirstRebuild)
        {
            _isFirstRebuild = false;
            foreach (var store in allStores.Where(store => store.Index.State == KnowledgeStoreIndexState.Indexing))
            {
                store.Index.State = KnowledgeStoreIndexState.Outdated;
                await stores.UpdateAsync(store, cancellationToken);
            }
            allStores = await stores.GetAllAsync(cancellationToken);
        }

        foreach (var store in allStores)
            if (ApplyCurrentIngestionVersion(store))
                await stores.UpdateAsync(store, cancellationToken);

        foreach (var snapshot in allStores.Where(x => x.Documents.Count > 0 && NeedsIndexing(x)))
        {
            try
            {
                snapshot.Index.State = KnowledgeStoreIndexState.Indexing;
                await stores.UpdateAsync(snapshot, cancellationToken);
                var rebuildAll = snapshot.Index.ForceRebuild ||
                    snapshot.Index.IndexedConfiguration is null ||
                    !snapshot.Configuration.Equals(snapshot.Index.IndexedConfiguration);

                var indexed = await knowledgeIndex.ReindexAsync(snapshot, rebuildAll, cancellationToken);

                var current = await stores.GetAsync(snapshot.Id, cancellationToken);
                if (current is null)
                    continue;
                if (!current.Configuration.Equals(snapshot.Configuration))
                {
                    current.Index.State = KnowledgeStoreIndexState.Outdated;
                    await stores.UpdateAsync(current, cancellationToken);
                    RequestRebuild();
                    continue;
                }

                // Only mark the source versions in the initial snapshot as indexed.
                foreach (var document in current.Documents)
                {
                    var previous = snapshot.Documents.FirstOrDefault(x => x.Id == document.Id);
                    if (previous is not null && document.SourceHash == previous.SourceHash)
                        document.IndexedSourceHash = previous.SourceHash;
                }

                current.Configuration.Dimensions = indexed.Dimensions;
                current.Index.IndexedConfiguration = indexed;
                current.Index.State = current.Documents.Count == 0
                    ? KnowledgeStoreIndexState.NotIndexed
                    : current.Documents.All(d => d.SourceHash == d.IndexedSourceHash) && current.Documents.Count == snapshot.Documents.Count
                        ? KnowledgeStoreIndexState.Ready
                        : KnowledgeStoreIndexState.Outdated;
                current.Index.ForceRebuild = false;
                current.Index.CompletedUtc = DateTime.UtcNow;
                current.Index.LastError = null;
                await stores.UpdateAsync(current, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var current = await stores.GetAsync(snapshot.Id, cancellationToken);
                if (current is not null)
                {
                    var configurationChanged = !current.Configuration.Equals(snapshot.Configuration);
                    current.Index.State = configurationChanged ? KnowledgeStoreIndexState.Outdated : KnowledgeStoreIndexState.Failed;
                    current.Index.LastError = configurationChanged ? null : ex.Message;
                    await stores.UpdateAsync(current, cancellationToken);
                }
                logger.LogError(ex, "Knowledge Store indexing failed for {StoreId}", snapshot.Id);
            }
            finally
            {
                progress.ClearStore(snapshot.Id);
            }
        }
    }

    internal static bool NeedsIndexing(KnowledgeStore store) =>
        store.Index.State != KnowledgeStoreIndexState.Failed &&
        (store.Index.State is KnowledgeStoreIndexState.NotIndexed or KnowledgeStoreIndexState.Outdated ||
         store.Documents.Any(document => document.SourceHash != document.IndexedSourceHash));

    internal static bool ApplyCurrentIngestionVersion(KnowledgeStore store)
    {
        if (store.Configuration.IngestionVersion == KnowledgeStoreIndexConfiguration.CurrentIngestionVersion)
            return false;
        store.Configuration.IngestionVersion = KnowledgeStoreIndexConfiguration.CurrentIngestionVersion;
        if (store.Index.State != KnowledgeStoreIndexState.Failed)
            store.Index.State = KnowledgeStoreIndexState.Outdated;
        return true;
    }
}
