using ChatClient.Domain.Models;

namespace ChatClient.Application.Services.Agentic;

/// <summary>One projection for the interactive transcript and stateless runtime events.</summary>
public static class HarnessEventViewProjection
{
    public static ToolInvocationViewState ToViewState(HarnessToolCallEvent value)
    {
        ArgumentNullException.ThrowIfNull(value);
        (ToolInvocationStatus Status, string? Result, string? Error, DateTimeOffset? CompletedAt) outcome = value switch
        {
            HarnessToolCallStarted => (ToolInvocationStatus.Running, null, null, null),
            HarnessToolCallCompleted completed => (ToolInvocationStatus.Succeeded, completed.Result, null, completed.CompletedAt),
            HarnessToolCallFailed failed => (ToolInvocationStatus.Failed, null, failed.Error, failed.CompletedAt),
            _ => throw new ArgumentOutOfRangeException(nameof(value))
        };

        return new ToolInvocationViewState(
            value.CallId, value.RegisteredName, value.OriginalName, value.Source, value.ServerName,
            value.BindingName, value.IsInteractive, value.Arguments, outcome.Result, outcome.Error,
            outcome.Status, value.StartedAt, outcome.CompletedAt);
    }

    public static void Apply(StreamingAppChatMessage stream, HarnessResponseEvent responseEvent)
    {
        switch (responseEvent)
        {
            case HarnessTextDelta text:
                stream.Append(text.Text);
                break;
            case HarnessReasoningDelta reasoning:
                stream.AppendReasoning(reasoning.Text);
                break;
            case HarnessToolCallStarted started:
                stream.StartToolInvocation(ToViewState(started));
                break;
            case HarnessToolCallEvent call when call is HarnessToolCallCompleted or HarnessToolCallFailed:
                stream.UpdateToolInvocation(ToViewState(call));
                break;
        }
    }
}
