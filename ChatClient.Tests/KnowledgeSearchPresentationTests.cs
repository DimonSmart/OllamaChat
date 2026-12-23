using ChatClient.Api.Client.Models;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class KnowledgeSearchPresentationTests
{
    [Fact]
    public void EmptySelectionAndEmptyStoreExplainWhatToDo()
    {
        Assert.Contains("Choose", KnowledgeSearchPresentation.UnavailableReason(null) ?? string.Empty);
        Assert.Contains("Upload documents", KnowledgeSearchPresentation.UnavailableReason(new KnowledgeStore()) ?? string.Empty);
    }

    [Theory]
    [InlineData(KnowledgeStoreIndexState.Indexing, "in progress")]
    [InlineData(KnowledgeStoreIndexState.Failed, "failed")]
    [InlineData(KnowledgeStoreIndexState.Outdated, "not ready")]
    [InlineData(KnowledgeStoreIndexState.NotIndexed, "not ready")]
    public void NonReadyIndexExplainsWhyDiagnosticSearchIsUnavailable(KnowledgeStoreIndexState state, string expected)
    {
        var store = CreateReadyStore();
        store.Index.State = state;
        Assert.Contains(expected, KnowledgeSearchPresentation.UnavailableReason(store) ?? string.Empty);
    }

    [Fact]
    public void OnlyCurrentIndexConfigurationEnablesSearch()
    {
        var store = CreateReadyStore();
        Assert.Null(KnowledgeSearchPresentation.UnavailableReason(store));

        store.Configuration.MaxChunkBytes++;
        Assert.NotNull(KnowledgeSearchPresentation.UnavailableReason(store));
    }

    [Fact]
    public void DiagnosticSearchTargetsOnlySelectedStoreAndBypassesProductionThreshold()
    {
        var id = Guid.NewGuid();
        var request = KnowledgeSearchPresentation.CreateDiagnosticRequest(id, "  example query  ");
        Assert.Equal(id, Assert.Single(request.KnowledgeStoreIds));
        Assert.Equal("example query", request.Query);
        Assert.Equal(5, request.MaxResults);
        Assert.Equal(RagRetrievalStrategy.Vector, request.Strategy);
        Assert.Null(request.MinVectorRelevanceScore);
        Assert.False(request.UseApplicationDefaultThreshold);
        Assert.Equal(0, request.AdjacentChunkCount);
        Assert.Null(request.MaxRetrievedContextTokens);
    }

    private static KnowledgeStore CreateReadyStore()
    {
        var store = new KnowledgeStore { Documents = [new KnowledgeDocument()] };
        store.Index.State = KnowledgeStoreIndexState.Ready;
        store.Index.IndexedConfiguration = store.Configuration.Clone();
        return store;
    }
}
