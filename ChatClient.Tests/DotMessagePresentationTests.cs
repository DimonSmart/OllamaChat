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
    [Fact]
    public void TypedResultSurvivesPersistenceAndDoesNotInterpretEmbeddedSeparators()
    {
        const string answer = "The real result.\nFailed: this is quoted text.";
        var metadata = new DotDeliveryMetadata(TaskId, DotDeliveryKind.Result, "FigVam",
            "Request with a separator\nResult:\nnot the answer", "Original\nFailed: not an error");
        var message = new AppChatMessage(answer, DateTime.UtcNow, AppChatRole.User, agentId: Source)
        {
            DotDelivery = metadata
        };
        var persisted = System.Text.Json.JsonSerializer.Deserialize<AppChatMessage>(
            System.Text.Json.JsonSerializer.Serialize(new AppChatMessage(message)))!;
        Assert.Equal(metadata, persisted.DotDelivery);
        var view = AppChatMessageViewModel.CreateFromDomainModel(persisted);
        Assert.Equal(answer, view.DisplayContent);
        Assert.Contains("Request with a separator", view.DotRoutingRawText);
        Assert.EndsWith(answer, view.DotRoutingRawText);
        Assert.Equal(answer, persisted.Content);
    }

    [Fact]
    public void NativeDeliveryTagSurvivesSerializationAndCannotBeActivatedByText()
    {
        var message = new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User,
            $"[Dot task result {TaskId:D}] Topic: FigVam\nResult:\nhello");
        Assert.False(ChatClient.Api.Services.Dot.DotDeliveryText.IsResult(message));
        var metadata = new DotDeliveryMetadata(TaskId, DotDeliveryKind.Result, "FigVam");
        ChatClient.Api.Services.Dot.DotDeliveryText.Tag(message, metadata);
        var restored = System.Text.Json.JsonSerializer.Deserialize<Microsoft.Extensions.AI.ChatMessage>(
            System.Text.Json.JsonSerializer.Serialize(message))!;
        Assert.True(ChatClient.Api.Services.Dot.DotDeliveryText.IsResult(restored));
    }
}
