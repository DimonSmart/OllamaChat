using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Client.ViewModels;
using ChatClient.Domain.Models;
using Microsoft.Extensions.AI;

namespace ChatClient.Tests;

public sealed class ContextMarksChatClientTests
{
    [Fact]
    public void ProjectionTagsNativeMessagesWithoutChangingOriginalsAndReportsMissingAnchors()
    {
        var user = new ChatMessage(ChatRole.User, "work") { MessageId = "u1" };
        var assistant = new ChatMessage(ChatRole.Assistant, "ready") { MessageId = "a1" };
        var next = new ChatMessage(ChatRole.User, "check") { MessageId = "u2" };
        var messages = new[] { user, assistant, next };
        var marks = new[]
        {
            new ChatContextMarkInfo("watch", DateTimeOffset.UtcNow, false, 8, "u1", "a1"),
            new ChatContextMarkInfo("elsewhere", DateTimeOffset.UtcNow, true, 2, "unavailable")
        };
        var projected = ContextMarksChatClient.Project(messages, marks);
        Assert.Equal(4, projected.Count);
        Assert.Equal(ChatRole.System, projected[0].Role);
        Assert.Contains("\"name\":\"elsewhere\"", projected[0].Text);
        Assert.Contains("\"hasNewerInput\":true", projected[0].Text);
        var tagged = projected.Single(m => m.MessageId == "a1");
        Assert.Contains("\"name\":\"watch\"", tagged.Text);
        Assert.Contains("\"gotoCount\":8", tagged.Text);
        Assert.Single(tagged.Contents);
        Assert.Equal("ready", assistant.Text);
        Assert.Same(user, projected.Single(m => m.MessageId == "u1"));
        Assert.Same(next, projected.Single(m => m.MessageId == "u2"));
        var again = ContextMarksChatClient.Project(messages, [marks[0] with { GotoCount = 9 }]);
        Assert.Equal(3, again.Count);
        Assert.Contains("\"gotoCount\":9", again[1].Text);
        Assert.DoesNotContain("\"gotoCount\":8", again[1].Text);
    }

    [Fact]
    public void ProjectionUsesLastAssistantOfMarkedTurnWhenProviderHasNoStableId()
    {
        var messages = new[]
        {
            new ChatMessage(ChatRole.User, "first") { MessageId = "u1" },
            new ChatMessage(ChatRole.Assistant, "intermediate"),
            new ChatMessage(ChatRole.Assistant, "final"),
            new ChatMessage(ChatRole.User, "next") { MessageId = "u2" },
            new ChatMessage(ChatRole.Assistant, "later")
        };
        var projected = ContextMarksChatClient.Project(messages,
            [new ChatContextMarkInfo("watch", DateTimeOffset.UtcNow, false, 0, "u1")]);
        Assert.Equal(messages.Length, projected.Count);
        Assert.Contains("Context mark", projected[2].Text);
        Assert.Equal("later", projected[4].Text);
        Assert.Equal("final", messages[2].Text);
    }

    [Fact]
    public void TranscriptTagsTrackCountsAndRemainAttachedToOriginalMessage()
    {
        var now = DateTimeOffset.UtcNow;
        var first = new AppChatMessageViewModel { Id = Guid.NewGuid(), Role = AppChatRole.Assistant };
        var second = new AppChatMessageViewModel { Id = Guid.NewGuid(), Role = AppChatRole.Assistant };
        var saved = new AppChatMessageViewModel { Id = Guid.NewGuid(), Role = AppChatRole.System, ContextMarkEvent = new("watch", now, 0, false, first.Id) };
        var rewind = new AppChatMessageViewModel { Id = Guid.NewGuid(), Role = AppChatRole.System, ContextMarkEvent = new("watch", now, 1, true, second.Id) };
        var tags = new ContextMarkTags([first, saved, second, rewind]);
        Assert.Equal(1, Assert.Single(tags.For(first.Id)).Count);
        Assert.Equal(1, Assert.Single(tags.For(second.Id)).Count);
        Assert.True(tags.IsAttached(saved.Id));
        Assert.True(tags.IsAttached(rewind.Id));
        var replaced = new AppChatMessageViewModel { Id = Guid.NewGuid(), Role = AppChatRole.System, ContextMarkEvent = new("WATCH", now.AddSeconds(1), 0, false, second.Id) };
        tags = new ContextMarkTags([first, saved, second, rewind, replaced]);
        Assert.True(Assert.Single(tags.For(first.Id)).IsReplaced);
        Assert.Equal(0, tags.For(second.Id).Last().Count);
        Assert.False(new ContextMarkTags([saved, second, rewind]).IsAttached(saved.Id));
    }
}
