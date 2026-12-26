using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using System.Text.Json;

namespace ChatClient.Tests;

public class HumanInputToolTests
{
    [Fact]
    public async Task ReplyResumesOnlyTheRequestThatWasAnswered()
    {
        using var mailbox = new ChatElicitationMailbox();
        var first = HumanInputTool.AskAsync(mailbox, "First", "Name?", TestContext.Current.CancellationToken);
        var second = HumanInputTool.AskAsync(mailbox, "Second", "Language?", TestContext.Current.CancellationToken);
        var request = mailbox.Pending.Single(x => x.Prompt.ServerName == "First");
        Assert.False(first.IsCompleted);
        Assert.True(mailbox.Respond(request.Id, McpElicitationResponse.Accept(new Dictionary<string, object?> { ["answer"] = "Dmitry" })));
        var result = JsonSerializer.SerializeToElement(await first);
        Assert.Equal("Answered", result.GetProperty("status").GetString());
        Assert.Equal("Dmitry", result.GetProperty("answer").GetString());
        Assert.False(second.IsCompleted);
        Assert.False(mailbox.Respond(request.Id, McpElicitationResponse.Decline));
        Assert.True(mailbox.Respond(Assert.Single(mailbox.Pending).Id, McpElicitationResponse.Decline));
        Assert.Equal("Declined", JsonSerializer.SerializeToElement(await second).GetProperty("status").GetString());
        Assert.Empty(mailbox.Pending);
    }

    [Fact]
    public async Task CancellationRemovesPendingQuestion()
    {
        using var mailbox = new ChatElicitationMailbox();
        using var cancellation = new CancellationTokenSource();
        var task = HumanInputTool.AskAsync(mailbox, "Agent", "Name?", cancellation.Token);
        var id = Assert.Single(mailbox.Pending).Id;
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Empty(mailbox.Pending);
        Assert.False(mailbox.Respond(id, McpElicitationResponse.Decline));
    }
}
