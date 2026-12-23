using ChatClient.Api.Client.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class ToolCallPresentationTests
{
    [Fact]
    public void CalculatorUsesReadableExpressionAndResultRatherThanMcpEnvelope()
    {
        var call = Create("Built-in Math MCP Server", "d884e315.evaluate_expression",
            """{"expression":"(37*19)+11"}""",
            """{"content":[{"type":"text","text":"{\"expression\":\"(37*19)+11\",\"result\":714}"}],"_meta":{"serverInfo":"technical"}}""");
        var presentation = ToolCallPresentation.From(call);
        Assert.Equal("Calculator", presentation.Title);
        Assert.Equal("(37*19)+11 → 714", presentation.Summary);
        Assert.Equal("714", presentation.Response);
    }

    [Fact]
    public void DelegationWaitShowsResultWithoutRunOrChatIdentifiers()
    {
        var call = Create("Built-in Chat Management MCP Server", "wait_for_response",
            """{"runId":"secret-id","waitForCompletion":true}""",
            """{"structuredContent":{"runId":"secret-id","chatId":"chat-id","status":"Completed","result":"WORKER-52"},"_meta":{}}""");
        var view = ToolCallPresentation.From(call);
        Assert.True(view.IsDelegation);
        Assert.Equal("Wait for chat", view.Title);
        Assert.Equal("WORKER-52", view.Response);
        Assert.DoesNotContain("secret-id", view.Request);
    }

    [Fact]
    public void GenericTextResultIsUnwrappedAndMalformedJsonDoesNotThrow()
    {
        var call = Create("Example MCP", "read_file", "not-json",
            """{"content":[{"type":"text","text":"File content"}],"_meta":{"trace":"hidden"}}""");
        var view = ToolCallPresentation.From(call);
        Assert.Equal("Read file", view.Title);
        Assert.Equal("not-json", view.Request);
        Assert.Equal("File content", view.Response);
    }

    private static ToolInvocationViewState Create(string server, string name, string args, string result) =>
        new("call", name, name, "MCP", server, null, false, args, result, null,
            ToolInvocationStatus.Succeeded, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
}
