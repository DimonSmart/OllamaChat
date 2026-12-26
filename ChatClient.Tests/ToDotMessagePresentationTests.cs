using ChatClient.Api.Client.Services;
using ChatClient.Api.Client.ViewModels;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class ToDotMessagePresentationTests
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
        Assert.False(view.IsAssistantPresentation);
        Assert.Equal(AppChatRole.User, view.Role);
        Assert.Equal(raw, view.ToDotRoutingRawText);
        Assert.Equal(raw, view.RawContent);
        Assert.Equal(raw, message.Content);
        Assert.DoesNotContain(TaskId.ToString(), view.DisplayHtmlContent);

        var row = new MemoryTimelineRow(Guid.NewGuid(), "FigVam", [message]);
        Assert.Contains("Set the cover.", row.Excerpt);
        Assert.DoesNotContain(TaskId.ToString(), row.Excerpt);
        Assert.Equal(raw, Assert.Single(row.RoutingDetails));

        view.UpdateFromDomainModel(new AppChatMessage("ordinary message", DateTime.UtcNow, AppChatRole.User));
        Assert.Null(view.ToDotRoutingRawText);
        Assert.Equal("ordinary message", view.DisplayContent);
        Assert.False(view.IsAssistantPresentation);
    }

    [Theory]
    [InlineData("Result:\nCover updated.", "Cover updated.", ToDotDeliveryKind.Result)]
    [InlineData("Failed: No access.", "Failed: No access.", ToDotDeliveryKind.Failed)]
    public void DelegatedResultDisplaysTheOutcome(string result, string expected, ToDotDeliveryKind kind)
    {
        var raw = $"[Dot task result {TaskId:D}] Topic: FigVam\nDelegated request: Set the cover.\nOriginal user message: Use the existing image.\n{result}";
        var visible = ToDotMessagePresentation.Parse(AppChatRole.User, Source, raw)!;
        Assert.Equal(expected, visible.VisibleText);
        Assert.Equal(raw, visible.RawText);
        Assert.Equal(kind, visible.Kind);
        var message = new AppChatMessage(raw, DateTime.UtcNow, AppChatRole.User, agentId: Source);
        var view = AppChatMessageViewModel.CreateFromDomainModel(message);
        Assert.True(view.IsAssistantPresentation);
        Assert.Equal(AppChatRole.User, view.Role);
        Assert.Equal(AppChatRole.User, message.Role);
    }

    [Fact]
    public void NormalMessagesAndMalformedEnvelopesAreNotModified()
    {
        var raw = $"[Dot task {TaskId:D}] Topic: FigVam\nDelegated request: Set the cover.";
        Assert.Null(ToDotMessagePresentation.Parse(AppChatRole.User, null, raw));
        Assert.Null(ToDotMessagePresentation.Parse(AppChatRole.Assistant, Source, raw));
        Assert.Null(ToDotMessagePresentation.Parse(AppChatRole.User, Source, "[Dot task not-a-guid] Topic: Foo\nDelegated request: hello"));
        Assert.Null(ToDotMessagePresentation.Parse(AppChatRole.User, Source, $"An ordinary message with GUID {TaskId:D}"));
    }
    [Fact]
    public void TypedResultSurvivesPersistenceAndDoesNotInterpretEmbeddedSeparators()
    {
        const string answer = "The real result.\nFailed: this is quoted text.";
        var metadata = new ToDotDeliveryMetadata(TaskId, ToDotDeliveryKind.Result, "FigVam",
            "Request with a separator\nResult:\nnot the answer", "Original\nFailed: not an error",
            EnvelopeVersion: ToDotDeliveryMetadata.CurrentEnvelopeVersion);
        var message = new AppChatMessage(answer, DateTime.UtcNow, AppChatRole.User, agentId: Source)
        {
            ToDotDelivery = metadata
        };
        var persisted = System.Text.Json.JsonSerializer.Deserialize<AppChatMessage>(
            System.Text.Json.JsonSerializer.Serialize(new AppChatMessage(message)))!;
        Assert.Equal(metadata, persisted.ToDotDelivery);
        var view = AppChatMessageViewModel.CreateFromDomainModel(persisted);
        Assert.Equal(answer, view.DisplayContent);
        Assert.True(view.IsAssistantPresentation);
        Assert.Equal(AppChatRole.User, view.Role);
        Assert.StartsWith("[ToDot task result ", view.ToDotRoutingRawText);
        Assert.Contains("Request with a separator", view.ToDotRoutingRawText);
        Assert.EndsWith(answer, view.ToDotRoutingRawText);
        Assert.Equal(answer, persisted.Content);
    }

    [Theory]
    [InlineData(ToDotDeliveryKind.Request, false)]
    [InlineData(ToDotDeliveryKind.Result, true)]
    [InlineData(ToDotDeliveryKind.Failed, true)]
    public void TypedDeliveryPlacementDoesNotChangeTheDomainRole(ToDotDeliveryKind kind, bool expected)
    {
        var message = new AppChatMessage("- First\n  - Nested", DateTime.UtcNow, AppChatRole.User, agentId: Source)
        {
            ToDotDelivery = new ToDotDeliveryMetadata(TaskId, kind, "FigVam")
        };
        var view = AppChatMessageViewModel.CreateFromDomainModel(message);
        Assert.Equal(expected, view.IsAssistantPresentation);
        Assert.Equal(AppChatRole.User, view.Role);
        Assert.Equal(AppChatRole.User, message.Role);
        Assert.Equal("- First\n  - Nested", message.Content);
        view.UpdateFromDomainModel(new AppChatMessage("Normal user message", DateTime.UtcNow, AppChatRole.User));
        Assert.False(view.IsAssistantPresentation);
        view.UpdateFromDomainModel(new AppChatMessage("Normal answer", DateTime.UtcNow, AppChatRole.Assistant));
        Assert.True(view.IsAssistantPresentation);
    }

    [Fact]
    public void NativeDeliveryTagSurvivesSerializationAndCannotBeActivatedByText()
    {
        var message = new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User,
            $"[ToDot task result {TaskId:D}] Topic: FigVam\nResult:\nhello");
        Assert.False(ChatClient.Api.Services.ToDot.ToDotDeliveryText.IsResult(message));
        var metadata = new ToDotDeliveryMetadata(TaskId, ToDotDeliveryKind.Result, "FigVam");
        ChatClient.Api.Services.ToDot.ToDotDeliveryText.Tag(message, metadata);
        var restored = System.Text.Json.JsonSerializer.Deserialize<Microsoft.Extensions.AI.ChatMessage>(
            System.Text.Json.JsonSerializer.Serialize(message))!;
        Assert.True(ChatClient.Api.Services.ToDot.ToDotDeliveryText.IsResult(restored));
    }
    [Fact]
    public void OldTypedDeliveryKeepsItsOriginalArchivalSourceHash()
    {
        var raw = $"[Dot task {TaskId:D}] Topic: FigVam\nDelegated request: Set the cover.";
        var original = new AppChatMessage(raw, DateTime.UtcNow, AppChatRole.User, agentId: Source);
        var historicalJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            original.Id,
            Content = "Set the cover.",
            original.Role,
            original.AgentId,
            DotDelivery = new { TaskId, Kind = ToDotDeliveryKind.Request, Topic = "FigVam" }
        });
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppChatMessage>(historicalJson)!;
        var metadata = Assert.IsType<ToDotDeliveryMetadata>(restored.ToDotDelivery);
        Assert.Equal(ToDotDeliveryMetadata.LegacyEnvelopeVersion, metadata.EnvelopeVersion);
        Assert.Equal(raw, ChatClient.Api.Services.ToDot.ToDotDeliveryText.ModelText(metadata, restored.Content));
        Assert.Equal(ChatClient.Api.Services.Dreaming.DreamingEpisodes.Hash([original]),
            ChatClient.Api.Services.Dreaming.DreamingEpisodes.Hash([restored]));
    }

    [Fact]
    public void OldNativeResultTagsRemainTrustedAfterRestore()
    {
        var message = new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "historical");
        message.AdditionalProperties = new Microsoft.Extensions.AI.AdditionalPropertiesDictionary
        {
            ["ollamachat.dot.delivery-kind"] = "Result",
            ["ollamachat.dot.task-id"] = TaskId.ToString("D")
        };
        Assert.True(ChatClient.Api.Services.ToDot.ToDotDeliveryText.IsResult(message));
    }
}
