using ChatClient.Api.Client.ViewModels;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class AppChatMessageViewModelTests
{
    [Fact]
    public void ContextMarkEventSurvivesPersistenceAndViewModelMapping()
    {
        var markEvent = new ChatContextMarkEvent("watch", DateTimeOffset.UtcNow, 3, true);
        var message = new AppChatMessage("rewind", DateTime.UtcNow, AppChatRole.System)
        { ContextMarkEvent = markEvent };
        var copy = new AppChatMessage(message);
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppChatMessage>(
            System.Text.Json.JsonSerializer.Serialize(copy))!;
        Assert.Equal(markEvent, AppChatMessageViewModel.CreateFromDomainModel(restored).ContextMarkEvent);
    }

    [Fact]
    public void UpdateFromDomainModel_MapsContentAndStatisticsIndependently()
    {
        var message = new AppChatMessage(
            "**Response**",
            DateTime.UtcNow,
            AppChatRole.Assistant,
            statistics: "technical metadata");

        var viewModel = new AppChatMessageViewModel().UpdateFromDomainModel(message);

        Assert.Equal(message.Content, viewModel.RawContent);
        Assert.Equal(message.Content, viewModel.Content);
        Assert.Equal(message.Statistics, viewModel.Statistics);
        Assert.NotEqual(viewModel.RawContent, viewModel.Statistics);
    }
}
