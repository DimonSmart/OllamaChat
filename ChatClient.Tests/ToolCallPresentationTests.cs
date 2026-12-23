using ChatClient.Api.Client.Services;
using ChatClient.Domain.Models;
using System.Text.Json;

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

    [Fact]
    public void ScheduledToolShowsUnicodeInRequestAndResultWithoutChangingStoredJson()
    {
        var args = """{"name":"daily-new-issues-check","message":"\u041f\u0440\u043e\u0432\u0435\u0440\u044c issues в Málaga","delayMinutes":1440,"repeat":true}""";
        var result = """{"structuredContent":{"\u0421\u0442\u0430\u0442\u0443\u0441":"\u0413\u043e\u0442\u043e\u0432\u043e"}}""";
        var call = Create("Built-in Scheduled Tasks MCP Server", "schedule", args, result);
        var view = ToolCallPresentation.From(call);

        Assert.Contains("Проверь issues в Málaga", view.Request);
        Assert.Contains("Статус", view.Response);
        Assert.Contains("Готово", view.Response);
        Assert.DoesNotContain("\\u04", view.Request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\\u04", view.Response!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(args, call.Arguments);
        Assert.Equal(result, call.Result);
        using var request = JsonDocument.Parse(view.Request);
        Assert.Equal("Проверь issues в Málaga", request.RootElement.GetProperty("message").GetString());
        Assert.Equal(1440, request.RootElement.GetProperty("delayMinutes").GetInt32());
        Assert.True(request.RootElement.GetProperty("repeat").GetBoolean());
    }

    [Fact]
    public void ReadableJsonPreservesLiteralEscapesAndValidJson()
    {
        const string expected = "Кириллица, café, \"quoted\"\n\\u0410 <script>";
        var formatted = ReadableJson.Format(new { message = expected });
        Assert.Contains("Кириллица, café", formatted);
        Assert.DoesNotContain("<script>", formatted);
        using var doc = JsonDocument.Parse(formatted);
        Assert.Equal(expected, doc.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public void InvalidLegacyToolTimestampDoesNotDisplayAbsurdDuration()
    {
        var call = Create("Example MCP", "schedule", "{}", "{}");
        var end = DateTimeOffset.UtcNow;
        Assert.Null(ToolCallPresentation.GetDuration(call with { StartedAt = DateTimeOffset.UnixEpoch, CompletedAt = end }));
        Assert.Null(ToolCallPresentation.GetDuration(call with { StartedAt = end, CompletedAt = end.AddSeconds(-1) }));
        Assert.Equal(TimeSpan.FromSeconds(2), ToolCallPresentation.GetDuration(call with { StartedAt = end.AddSeconds(-2), CompletedAt = end }));
    }

    private static ToolInvocationViewState Create(string server, string name, string args, string result) =>
        new("call", name, name, "MCP", server, null, false, args, result, null,
            ToolInvocationStatus.Succeeded, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
}
