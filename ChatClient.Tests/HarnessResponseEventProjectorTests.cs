using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Api.Services.Sandbox;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatClient.Tests;

public sealed class HarnessResponseEventProjectorTests
{
    [Fact]
    public void Project_MapsTextCallAndResultByCallId()
    {
        var projector = new HarnessResponseEventProjector(
            NullLogger<HarnessResponseEventProjector>.Instance).CreateProjection();
        var metadata = new Dictionary<string, AgenticRegisteredTool>(StringComparer.OrdinalIgnoreCase)
        {
            ["registered_search"] = new(
                "registered_search", "Docs", "search", "mcp", "Project docs", true, null!)
        };
        var startedAt = DateTimeOffset.UtcNow;

        var startEvents = projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
        [
            new TextContent("Searching"),
            new FunctionCallContent("call-1", "registered_search", new Dictionary<string, object?>
            {
                ["query"] = "Harness"
            })
        ])
        { CreatedAt = startedAt }, metadata);
        var resultEvents = projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
        [
            new FunctionResultContent("call-1", new { hits = 2 })
        ]), metadata);

        Assert.Equal("Searching", Assert.IsType<HarnessTextDelta>(startEvents[0]).Text);
        var started = Assert.IsType<HarnessToolCallStarted>(startEvents[1]);
        Assert.Equal("call-1", started.CallId);
        Assert.Equal("search", started.OriginalName);
        Assert.Equal("Docs", started.ServerName);
        Assert.Equal("Project docs", started.BindingName);
        Assert.Contains("Harness", started.Arguments);

        var completed = Assert.IsType<HarnessToolCallCompleted>(Assert.Single(resultEvents));
        Assert.Equal(started.CallId, completed.CallId);
        Assert.Equal(started.StartedAt, completed.StartedAt);
        Assert.Contains("2", completed.Result);
    }

    [Fact]
    public void Project_MeasuresToolDurationUsingLocalClockRatherThanProviderTimestamps()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
        var projector = new HarnessResponseEventProjector(
            NullLogger<HarnessResponseEventProjector>.Instance, clock).CreateProjection();
        var metadata = new Dictionary<string, AgenticRegisteredTool>();
        var started = Assert.IsType<HarnessToolCallStarted>(Assert.Single(projector.Project(
            new AgentResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("call-time", "schedule")])
            { CreatedAt = DateTimeOffset.UnixEpoch }, metadata)));

        clock.Now += TimeSpan.FromSeconds(2.5);
        var completed = Assert.IsType<HarnessToolCallCompleted>(Assert.Single(projector.Project(
            new AgentResponseUpdate(ChatRole.Assistant, [new FunctionResultContent("call-time", new { ok = true })])
            { CreatedAt = DateTimeOffset.UnixEpoch.AddDays(1) }, metadata)));

        Assert.Equal(clock.Now - TimeSpan.FromSeconds(2.5), started.StartedAt);
        Assert.Equal(started.StartedAt, completed.StartedAt);
        Assert.Equal(TimeSpan.FromSeconds(2.5), completed.CompletedAt - completed.StartedAt);
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Project_MapsFailureAndIgnoresUnknownContent()
    {
        var projector = new HarnessResponseEventProjector(
            NullLogger<HarnessResponseEventProjector>.Instance).CreateProjection();
        var metadata = new Dictionary<string, AgenticRegisteredTool>();
        projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
        [
            new FunctionCallContent("call-2", "broken")
        ]), metadata);
        var failedResult = new FunctionResultContent("call-2", null)
        {
            Exception = new InvalidOperationException("boom")
        };

        var events = projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
        [
            new UnknownContent(),
            failedResult
        ]), metadata);

        var failed = Assert.IsType<HarnessToolCallFailed>(Assert.Single(events));
        Assert.Equal("call-2", failed.CallId);
        Assert.Equal("boom", failed.Error);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(0, true, true)]
    public void Project_NativeShellOutcomeReflectsProcessExit(int exit, bool timedOut, bool failed)
    {
        var projector = new HarnessResponseEventProjector(NullLogger<HarnessResponseEventProjector>.Instance).CreateProjection();
        var metadata = new Dictionary<string, AgenticRegisteredTool>();
        projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
            [new FunctionCallContent("shell", SandboxToolNames.RunShell)]), metadata);
        var outcome = JsonSerializer.SerializeToElement(new SandboxShellToolResult("out", "err", exit, timedOut));
        var events = projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
            [new FunctionResultContent("shell", outcome)]), metadata);
        if (failed)
            Assert.Contains("exit_code", Assert.IsType<HarnessToolCallFailed>(Assert.Single(events)).Error);
        else
            Assert.IsType<HarnessToolCallCompleted>(Assert.Single(events));
    }

    [Fact]
    public void Project_ProtocolErrorIsFailedButArbitraryTextIsNotParsed()
    {
        var projector = new HarnessResponseEventProjector(NullLogger<HarnessResponseEventProjector>.Instance).CreateProjection();
        var metadata = new Dictionary<string, AgenticRegisteredTool>
        {
            ["search"] = new("search", "Docs", "search", "mcp", null, false, null!)
        };
        projector.Project(new AgentResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("error", "search")]), metadata);
        var outcome = new ModelContextProtocol.Protocol.CallToolResult { IsError = true };
        Assert.IsType<HarnessToolCallFailed>(Assert.Single(projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
            [new FunctionResultContent("error", outcome)]), metadata)));
        projector.Project(new AgentResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("text", "search")]), metadata);
        Assert.IsType<HarnessToolCallCompleted>(Assert.Single(projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
            [new FunctionResultContent("text", "error happened in example text")]), metadata)));
    }

    [Fact]
    public void Project_SerializesToolResultWithoutEscapingUnicode()
    {
        var projector = new HarnessResponseEventProjector(
            NullLogger<HarnessResponseEventProjector>.Instance).CreateProjection();
        var metadata = new Dictionary<string, AgenticRegisteredTool>();
        projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
        [
            new FunctionCallContent("call-3", "profile")
        ]), metadata);

        var events = projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
        [
            new FunctionResultContent("call-3", new { name = "Дима" })
        ]), metadata);

        var completed = Assert.IsType<HarnessToolCallCompleted>(Assert.Single(events));
        Assert.Contains("Дима", completed.Result);
        Assert.DoesNotContain("\\u", completed.Result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Project_MapsToolApprovalRequest()
    {
        var projector = new HarnessResponseEventProjector(
            NullLogger<HarnessResponseEventProjector>.Instance).CreateProjection();
        var approval = new ToolApprovalRequestContent(
            "approval-1",
            new FunctionCallContent("call-4", "protected_operation", new Dictionary<string, object?>
            {
                ["value"] = "test"
            }));

        var approvalEvent = Assert.IsType<HarnessToolApprovalRequested>(Assert.Single(projector.Project(
            new AgentResponseUpdate(ChatRole.Assistant, [approval]),
            new Dictionary<string, AgenticRegisteredTool>())));

        Assert.Equal("approval-1", approvalEvent.RequestId);
        Assert.Equal("protected_operation", approvalEvent.ToolName);
        Assert.Contains("test", approvalEvent.Arguments);
    }

    [Fact]
    public void Project_HidesBackgroundAgentControlCallsAndResults()
    {
        var projector = new HarnessResponseEventProjector(
            NullLogger<HarnessResponseEventProjector>.Instance).CreateProjection();
        var metadata = new Dictionary<string, AgenticRegisteredTool>();

        var callEvents = projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
        [
            new FunctionCallContent("background-call", "background_agents_start")
        ]), metadata);
        var resultEvents = projector.Project(new AgentResponseUpdate(ChatRole.Assistant,
        [
            new FunctionResultContent("background-call", new { taskId = "task-1" })
        ]), metadata);

        Assert.Empty(callEvents);
        Assert.Empty(resultEvents);
    }

    private sealed class UnknownContent : AIContent;
}
