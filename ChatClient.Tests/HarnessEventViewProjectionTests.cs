using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class HarnessEventViewProjectionTests
{
    [Fact]
    public void ProjectsTextReasoningAndToolLifecycleWithoutDuplicateRows()
    {
        var started = DateTimeOffset.UtcNow;
        var completed = started.AddSeconds(1);
        var stream = new StreamingAppChatMessage("", DateTime.UtcNow, AppChatRole.Assistant);

        HarnessEventViewProjection.Apply(stream, new HarnessReasoningDelta("thinking"));
        HarnessEventViewProjection.Apply(stream, new HarnessTextDelta("answer"));
        HarnessEventViewProjection.Apply(stream, new HarnessToolCallStarted(
            "call-1", "registered", "original", "mcp", "server", "binding", true, "{}", started));

        var running = Assert.Single(stream.ToolInvocations);
        Assert.Equal(ToolInvocationStatus.Running, running.Status);
        Assert.Null(running.CompletedAt);

        HarnessEventViewProjection.Apply(stream, new HarnessToolCallCompleted(
            "call-1", "registered", "original", "mcp", "server", "binding", true, "{}", "result", started, completed));
        var succeeded = Assert.Single(stream.ToolInvocations);
        Assert.Equal(ToolInvocationStatus.Succeeded, succeeded.Status);
        Assert.Equal("result", succeeded.Result);
        Assert.Equal(completed, succeeded.CompletedAt);

        HarnessEventViewProjection.Apply(stream, new HarnessToolCallFailed(
            "call-2", "registered", "original", "mcp", "server", "binding", true, "{}", "error", started, completed));
        var failed = Assert.Single(stream.ToolInvocations, invocation => invocation.CallId == "call-2");
        Assert.Equal(ToolInvocationStatus.Failed, failed.Status);
        Assert.Equal("error", failed.Error);
        Assert.Equal("binding", failed.BindingName);
        Assert.True(failed.IsInteractive);
        Assert.Equal("<think>thinking</think>answer", stream.Content);
    }
}
