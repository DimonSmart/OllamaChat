using ChatClient.Api.Client.Services;
using ChatClient.Api.Client.ViewModels;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class DotMessagePresentationTests
{
    private static readonly string Source = $"chat:{Guid.NewGuid():D}";
    private static readonly Guid TaskId = Guid.NewGuid();

    [Fact]
    public void DelegatedRequestDisplaysOnlyTheRequestAndRetainsRawText()
    {
        var raw = $"[Dot task {TaskId:D}] Topic: FigVam\nDelegated request: Set the cover.\nOriginal user message (use only the part relevant to this topic):\nUse the existing image.";
        var message = new AppChatMessage(raw, DateTime.UtcNow, AppChatRole.User, agentId: Source);
        var view = AppChatMessageViewModel.CreateFromDomainModel(message);
        Assert.Equal("Set the cover.", view.DisplayContent);
        Assert.Equal(raw, view.DotRoutingRawText);
        Assert.Equal(raw, view.RawContent);
        Assert.Equal(raw, message.Content);
        Assert.DoesNotContain(TaskId.ToString(), view.DisplayHtmlContent);

        var row = new MemoryTimelineRow(Guid.NewGuid(), "FigVam", [message]);
        Assert.Contains("Set the cover.", row.Excerpt);
        Assert.DoesNotContain(TaskId.ToString(), row.Excerpt);
        Assert.Equal(raw, Assert.Single(row.RoutingDetails));

        view.UpdateFromDomainModel(new AppChatMessage("ordinary message", DateTime.UtcNow, AppChatRole.User));
        Assert.Null(view.DotRoutingRawText);
        Assert.Equal("ordinary message", view.DisplayContent);
    }

    [Theory]
    [InlineData("Result:\nCover updated.", "Cover updated.")]
    [InlineData("Failed: No access.", "Failed: No access.")]
    public void DelegatedResultDisplaysTheOutcome(string result, string expected)
    {
        var raw = $"[Dot task result {TaskId:D}] Topic: FigVam\nDelegated request: Set the cover.\nOriginal user message: Use the existing image.\n{result}";
        var visible = DotMessagePresentation.Parse(AppChatRole.User, Source, raw)!;
        Assert.Equal(expected, visible.VisibleText);
        Assert.Equal(raw, visible.RawText);
    }

    [Fact]
    public void NormalMessagesAndMalformedEnvelopesAreNotModified()
    {
        var raw = $"[Dot task {TaskId:D}] Topic: FigVam\nDelegated request: Set the cover.";
        Assert.Null(DotMessagePresentation.Parse(AppChatRole.User, null, raw));
        Assert.Null(DotMessagePresentation.Parse(AppChatRole.Assistant, Source, raw));
        Assert.Null(DotMessagePresentation.Parse(AppChatRole.User, Source, "[Dot task not-a-guid] Topic: Foo\nDelegated request: hello"));
        Assert.Null(DotMessagePresentation.Parse(AppChatRole.User, Source, $"An ordinary message with GUID {TaskId:D}"));
    }
}
