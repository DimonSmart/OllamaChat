using ChatClient.Api.Services;
using ChatClient.Api.Services.Rag;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using Moq;

namespace ChatClient.Tests;

public sealed class KnowledgeStoreRegressionTests
{
    [Fact]
    public async Task UpdateAsync_ConfigurationChangeMakesReadyStoreOutdated()
    {
        var store = CreateReadyStore("Knowledge", 2);
        var repository = new Mock<IKnowledgeStoreRepository>(MockBehavior.Strict);
        repository.Setup(service => service.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([store]);
        repository.Setup(service => service.SaveAsync(store, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var indexer = new Mock<IKnowledgeIndexBackgroundService>(MockBehavior.Strict);
        indexer.Setup(service => service.RequestRebuild());
        var service = new KnowledgeStoreService(
            repository.Object,
            Mock.Of<IKnowledgeDocumentStorage>(),
            Mock.Of<IKnowledgeDocumentIngestionService>(),
            Mock.Of<IAgentTemplateService>(),
            Mock.Of<IUserSettingsService>(),
            indexer.Object);
        store.Configuration.MaxChunkBytes++;

        await service.UpdateAsync(store, TestContext.Current.CancellationToken);

        Assert.Equal(KnowledgeStoreIndexState.Outdated, store.Index.State);
        indexer.Verify(service => service.RequestRebuild(), Times.Once);
    }

    [Fact]
    public async Task RequestReindexAsync_RequestsFullRebuildAndKeepsActiveIndexingState()
    {
        var store = CreateReadyStore("Knowledge", 2);
        store.Index.State = KnowledgeStoreIndexState.Indexing;
        var repository = new Mock<IKnowledgeStoreRepository>(MockBehavior.Strict);
        repository.Setup(service => service.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([store]);
        repository.Setup(service => service.SaveAsync(store, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var indexer = new Mock<IKnowledgeIndexBackgroundService>(MockBehavior.Strict);
        indexer.Setup(service => service.RequestRebuild());
        var service = new KnowledgeStoreService(
            repository.Object,
            Mock.Of<IKnowledgeDocumentStorage>(),
            Mock.Of<IKnowledgeDocumentIngestionService>(),
            Mock.Of<IAgentTemplateService>(),
            Mock.Of<IUserSettingsService>(),
            indexer.Object);

        await service.RequestReindexAsync(store.Id, TestContext.Current.CancellationToken);

        Assert.True(store.Index.ForceRebuild);
        Assert.Equal(KnowledgeStoreIndexState.Indexing, store.Index.State);
        indexer.Verify(service => service.RequestRebuild(), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_FailedStoreDoesNotRequestAnotherRebuild()
    {
        var store = CreateReadyStore("Knowledge", 2);
        store.Index.State = KnowledgeStoreIndexState.Failed;
        var repository = new Mock<IKnowledgeStoreRepository>(MockBehavior.Strict);
        repository.Setup(service => service.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([store]);
        repository.Setup(service => service.SaveAsync(store, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var indexer = new Mock<IKnowledgeIndexBackgroundService>(MockBehavior.Strict);
        var service = new KnowledgeStoreService(
            repository.Object,
            Mock.Of<IKnowledgeDocumentStorage>(),
            Mock.Of<IKnowledgeDocumentIngestionService>(),
            Mock.Of<IAgentTemplateService>(),
            Mock.Of<IUserSettingsService>(),
            indexer.Object);

        await service.UpdateAsync(store, TestContext.Current.CancellationToken);

        indexer.Verify(service => service.RequestRebuild(), Times.Never);
    }

    [Fact]
    public void NeedsIndexing_FailedStoreIsNotAutomaticallyRetried()
    {
        var store = CreateReadyStore("Knowledge", 2);
        store.Index.State = KnowledgeStoreIndexState.Failed;
        store.Documents[0].SourceHash = "current";
        store.Documents[0].IndexedSourceHash = "previous";

        Assert.False(KnowledgeIndexBackgroundService.NeedsIndexing(store));
    }

    [Fact]
    public void ApplyCurrentIngestionVersion_MarksLegacyStoreOutdated()
    {
        var store = CreateReadyStore("Knowledge", 2);
        store.Configuration.IngestionVersion = "markdown-header-v2";

        var changed = KnowledgeIndexBackgroundService.ApplyCurrentIngestionVersion(store);

        Assert.True(changed);
        Assert.Equal(KnowledgeStoreIndexConfiguration.CurrentIngestionVersion, store.Configuration.IngestionVersion);
        Assert.Equal(KnowledgeStoreIndexState.Outdated, store.Index.State);
    }

    [Fact]
    public void ApplyCurrentIngestionVersion_PreservesFailedState()
    {
        var store = CreateReadyStore("Knowledge", 2);
        store.Index.State = KnowledgeStoreIndexState.Failed;
        store.Configuration.IngestionVersion = "markdown-header-v2";

        var changed = KnowledgeIndexBackgroundService.ApplyCurrentIngestionVersion(store);

        Assert.True(changed);
        Assert.Equal(KnowledgeStoreIndexState.Failed, store.Index.State);
    }

    private static KnowledgeStore CreateReadyStore(string name, int dimensions)
    {
        var configuration = new KnowledgeStoreIndexConfiguration { ServerId = Guid.NewGuid(), Model = "embedding", Dimensions = dimensions };
        return new KnowledgeStore
        {
            Name = name,
            Configuration = configuration.Clone(),
            Index = new KnowledgeStoreIndexMetadata { State = KnowledgeStoreIndexState.Ready, IndexedConfiguration = configuration.Clone() },
            Documents = [new KnowledgeDocument { FileName = "notes.md" }]
        };
    }
}
