using ChatClient.Api.Services.BuiltIn;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class BuiltInChatAutonomyMcpTests
{
    [Fact]
    public async Task ToolsExposeOnlyAgentArgumentsAndRejectUnboundCaller()
    {
        await using var host = new BuiltInMcpTestHost();
        var context = await host.ConnectAsync(new McpServerSessionBinding
        { ServerId = BuiltInChatContextMcpServerTools.Descriptor.Id });
        var tools = await context.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "mark", "rewind" }, tools.Select(t => t.Name).Order().ToArray());
        var denied = await context.CallToolAsync("mark", new Dictionary<string, object?> { ["name"] = "test" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(denied.IsError);
        await host.DisconnectAsync();

        var schedule = await host.ConnectAsync(new McpServerSessionBinding
        { ServerId = BuiltInScheduledTasksMcpServerTools.Descriptor.Id });
        tools = await schedule.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "cancel_schedule", "list_schedules", "schedule" }, tools.Select(t => t.Name).Order().ToArray());
        var result = await schedule.CallToolAsync("schedule", new Dictionary<string, object?>
        {
            ["name"] = "watch",
            ["message"] = "check",
            ["delayMinutes"] = 5,
            ["repeat"] = true
        }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.IsError);
    }
}
