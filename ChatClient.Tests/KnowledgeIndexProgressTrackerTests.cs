using ChatClient.Application.Services;

namespace ChatClient.Tests;

public sealed class KnowledgeIndexProgressTrackerTests
{
    [Fact]
    public void TracksAndClearsDocumentProgress()
    {
        var tracker = new KnowledgeIndexProgressTracker();
        var storeId = Guid.NewGuid();
        var firstDocumentId = Guid.NewGuid();
        var secondDocumentId = Guid.NewGuid();

        tracker.Begin(storeId, firstDocumentId);
        tracker.Begin(storeId, secondDocumentId);
        Assert.False(tracker.Get(storeId, firstDocumentId)!.Completed);
        tracker.Complete(storeId, firstDocumentId);
        Assert.True(tracker.Get(storeId, firstDocumentId)!.Completed);
        Assert.False(tracker.Get(storeId, secondDocumentId)!.Completed);
        tracker.ClearStore(storeId);
        Assert.Null(tracker.Get(storeId, firstDocumentId));
        Assert.Null(tracker.Get(storeId, secondDocumentId));
    }
}
