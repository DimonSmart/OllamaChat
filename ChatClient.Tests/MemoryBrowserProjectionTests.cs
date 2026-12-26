using ChatClient.Api.Client.Layout;
using ChatClient.Api.Client.Services;
using ChatClient.Api.Services.Dreaming;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class MemoryBrowserProjectionTests
{
    [Fact]
    public void MapUsesActualParentTreeAndKeepsOrphanedChatsAccessible()
    {
        var root = Guid.NewGuid();
        var child = Guid.NewGuid();
        var grandson = Guid.NewGuid();
        var orphan = Guid.NewGuid();
        SavedChatSummary Item(Guid id, string title, Guid? parent = null) =>
            new(id, title, "Agent", DateTime.UtcNow, DateTime.UtcNow, null, parent);
        var chats = new[] { Item(root, "Dot"), Item(child, "FigVam", root), Item(grandson, "OAuth", child), Item(orphan, "Other", Guid.NewGuid()) };
        Assert.Equal(new[] { root, orphan }, MemoryBrowserProjection.Roots(chats).Select(c => c.Id));
        Assert.Equal(new[] { root, child, grandson }, MemoryBrowserProjection.Family(chats, root).Select(c => c.Id));
        Assert.Equal(new[] { orphan }, MemoryBrowserProjection.Family(chats, orphan).Select(c => c.Id));
        Assert.Equal(ActivitySection.Memory, ApplicationNavigation.SectionFor(new Uri("http://localhost/memory")));
    }

    [Fact]
    public void TimelineProjectsTwoNonconsecutiveFragmentsWithoutChangingOriginalChronology()
    {
        var chat = DreamingTests.Discussion();
        chat.Title = "FigVam";
        var memory = Assert.Single(DreamingEpisodes.Validate(DreamingEpisodes.Candidate(chat, []),
            """{"episodes":[{"turns":[1,3],"title":"OAuth","summary":"Fixed discovery"}]}"""));
        var original = chat.Messages.Select(m => m.Id).ToArray();
        var rows = MemoryBrowserProjection.Timeline(chat, [memory]);
        Assert.Equal(15, rows.Count);
        Assert.Equal(memory.Id, rows[0].Memory!.Id);
        Assert.Equal(new DreamingFragment(1, 2, 2), rows[0].Fragment);
        Assert.Null(rows[1].Memory);
        Assert.Equal(chat.Messages[2].Id, rows[1].FirstMessageId);
        Assert.Equal(memory.Id, rows[2].Memory!.Id);
        Assert.Equal(new DreamingFragment(2, 2, 2), rows[2].Fragment);
        Assert.Equal(original, rows.SelectMany(r => r.Messages).Select(m => m.Id));
        Assert.Equal(original, chat.Messages.Select(m => m.Id));
        Assert.True(MemoryBrowserProjection.Matches(memory, "DISCOVERY"));
    }
}
