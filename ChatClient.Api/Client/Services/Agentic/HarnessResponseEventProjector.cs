using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;
using ChatClient.Api.Services.Sandbox;
using ChatClient.Application.Services.Sandbox;
using ModelContextProtocol.Protocol;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ChatClient.Api.Client.Services.Agentic;

public sealed class HarnessResponseEventProjector(ILogger<HarnessResponseEventProjector> logger, TimeProvider? timeProvider = null)
{
    internal Projection CreateProjection() => new(logger, timeProvider ?? TimeProvider.System);

    internal sealed class Projection(ILogger logger, TimeProvider clock)
    {
        private static readonly JsonSerializerOptions DisplayJsonOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly Dictionary<string, PendingToolCall> _pendingCalls = new(StringComparer.Ordinal);
        private readonly HashSet<string> _suppressedCallIds = new(StringComparer.Ordinal);

        public IReadOnlyList<HarnessResponseEvent> Project(
            AgentResponseUpdate update,
            IReadOnlyDictionary<string, AgenticRegisteredTool> metadataByName)
        {
            ArgumentNullException.ThrowIfNull(update);
            List<HarnessResponseEvent> events = [];

            if (!string.IsNullOrWhiteSpace(update.ResponseId))
            {
                events.Add(new HarnessResponseMetadata(update.ResponseId, null));
            }

            foreach (var content in update.Contents)
            {
                switch (content)
                {
                    case TextReasoningContent reasoning when !string.IsNullOrEmpty(reasoning.Text):
                        events.Add(new HarnessReasoningDelta(reasoning.Text));
                        break;

                    case TextContent text when !string.IsNullOrEmpty(text.Text):
                        events.Add(new HarnessTextDelta(text.Text));
                        break;

                    case FunctionCallContent call when IsBackgroundAgentControlCall(call.Name):
                        _suppressedCallIds.Add(call.CallId);
                        break;

                    case FunctionCallContent call:
                        events.Add(ProjectCall(call, metadataByName));
                        break;

                    case FunctionResultContent result when _suppressedCallIds.Remove(result.CallId):
                        break;

                    case FunctionResultContent result:
                        events.Add(ProjectResult(result));
                        break;

                    case ToolApprovalRequestContent approval:
                        var (toolName, arguments) = approval.ToolCall switch
                        {
                            FunctionCallContent functionCall =>
                                (functionCall.Name, Serialize(functionCall.Arguments)),
                            McpServerToolCallContent mcpCall =>
                                (mcpCall.Name, Serialize(mcpCall.Arguments)),
                            _ => ("unknown", "{}")
                        };
                        events.Add(new HarnessToolApprovalRequested(
                            approval.RequestId,
                            toolName,
                            arguments));
                        break;

                    default:
                        logger.LogDebug(
                            "Ignoring unsupported Harness response content type {ContentType}.",
                            content.GetType().FullName);
                        break;
                }
            }

            return events;
        }

        private static bool IsBackgroundAgentControlCall(string name) =>
            name.StartsWith("background_agents_", StringComparison.Ordinal);

        private HarnessToolCallStarted ProjectCall(
            FunctionCallContent call,
            IReadOnlyDictionary<string, AgenticRegisteredTool> metadataByName)
        {
            // Provider response timestamps can be missing, stale or Unix epoch.
            // Measure observed tool events against the same application clock.
            var startedAt = clock.GetUtcNow();
            if (call.RawRepresentation is ToolInvocationViewState projected)
            {
                var projectedPending = new PendingToolCall(
                    projected.CallId,
                    projected.RegisteredName,
                    projected.OriginalName,
                    projected.Source,
                    projected.ServerName,
                    projected.BindingName,
                    projected.IsInteractive,
                    projected.Arguments,
                    projected.StartedAt);
                _pendingCalls[projected.CallId] = projectedPending;
                return new HarnessToolCallStarted(
                    projectedPending.CallId,
                    projectedPending.RegisteredName,
                    projectedPending.OriginalName,
                    projectedPending.Source,
                    projectedPending.ServerName,
                    projectedPending.BindingName,
                    projectedPending.IsInteractive,
                    projectedPending.Arguments,
                    projectedPending.StartedAt);
            }

            metadataByName.TryGetValue(call.Name, out var metadata);
            var pending = new PendingToolCall(
                call.CallId,
                call.Name,
                metadata?.ToolName ?? call.Name,
                metadata?.Source ?? "unknown",
                metadata?.ServerName ?? "unknown",
                metadata?.BindingName,
                metadata?.MayRequireUserInput ?? false,
                Serialize(call.Arguments),
                startedAt);
            _pendingCalls[call.CallId] = pending;

            return new HarnessToolCallStarted(
                pending.CallId,
                pending.RegisteredName,
                pending.OriginalName,
                pending.Source,
                pending.ServerName,
                pending.BindingName,
                pending.IsInteractive,
                pending.Arguments,
                pending.StartedAt);
        }

        private HarnessResponseEvent ProjectResult(FunctionResultContent result)
        {
            var completedAt = clock.GetUtcNow();
            if (result.RawRepresentation is ToolInvocationViewState projected)
            {
                _pendingCalls.Remove(projected.CallId);
                return projected.Status == ToolInvocationStatus.Succeeded
                    ? new HarnessToolCallCompleted(
                        projected.CallId, projected.RegisteredName, projected.OriginalName,
                        projected.Source, projected.ServerName, projected.BindingName,
                        projected.IsInteractive, projected.Arguments, projected.Result ?? "null",
                        projected.StartedAt, projected.CompletedAt ?? completedAt)
                    : new HarnessToolCallFailed(
                        projected.CallId, projected.RegisteredName, projected.OriginalName,
                        projected.Source, projected.ServerName, projected.BindingName,
                        projected.IsInteractive, projected.Arguments,
                        projected.Error ?? "Tool invocation failed.", projected.StartedAt,
                        projected.CompletedAt ?? completedAt);
            }

            if (!_pendingCalls.Remove(result.CallId, out var pending))
            {
                pending = new PendingToolCall(
                    result.CallId,
                    "unknown",
                    "unknown",
                    "unknown",
                    "unknown",
                    null,
                    false,
                    "{}",
                    completedAt);
            }

            if (result.Exception is { } exception)
            {
                return new HarnessToolCallFailed(
                    pending.CallId,
                    pending.RegisteredName,
                    pending.OriginalName,
                    pending.Source,
                    pending.ServerName,
                    pending.BindingName,
                    pending.IsInteractive,
                    pending.Arguments,
                    exception.Message,
                    pending.StartedAt,
                    completedAt);
            }

            if (GetKnownFailure(pending.RegisteredName, pending.Source, result.RawRepresentation is CallToolResult ? result.RawRepresentation : result.Result) is { } failure)
            {
                return new HarnessToolCallFailed(
                    pending.CallId, pending.RegisteredName, pending.OriginalName,
                    pending.Source, pending.ServerName, pending.BindingName,
                    pending.IsInteractive, pending.Arguments, failure, pending.StartedAt, completedAt);
            }

            return new HarnessToolCallCompleted(
                pending.CallId,
                pending.RegisteredName,
                pending.OriginalName,
                pending.Source,
                pending.ServerName,
                pending.BindingName,
                pending.IsInteractive,
                pending.Arguments,
                Serialize(result.Result),
                pending.StartedAt,
                completedAt);
        }

        private static string? GetKnownFailure(string toolName, string source, object? result)
        {
            // Only inspect recognized protocol types or the exact native shell contract.
            // No guessing from strings (which may contain arbitrary user or repository text).
            if (toolName == SandboxToolNames.RunShell && source == "unknown")
            {
                var shell = result as SandboxShellToolResult;
                if (shell is null && result is JsonElement { ValueKind: JsonValueKind.Object } json &&
                    json.TryGetProperty("timed_out", out _) &&
                    (json.TryGetProperty("exit_code", out _) || json.TryGetProperty("denied", out _)))
                {
                    try
                    { shell = json.Deserialize<SandboxShellToolResult>(); }
                    catch (JsonException) { }
                }
                if (shell is not null && (shell.Denied || shell.TimedOut || shell.ExitCode is not 0))
                    return Serialize(shell);
            }
            if (source is "mcp" or "application")
            {
                if (result is CallToolResult { IsError: true })
                    return Serialize(result);
                if (result is JsonElement { ValueKind: JsonValueKind.Object } json &&
                    (json.TryGetProperty("isError", out var error) || json.TryGetProperty("IsError", out error)) &&
                    error.ValueKind == JsonValueKind.True &&
                    (json.TryGetProperty("content", out _) || json.TryGetProperty("Content", out _) ||
                     json.TryGetProperty("structuredContent", out _) || json.TryGetProperty("StructuredContent", out _)))
                    return Serialize(result);
            }

            return null;
        }

        private static string Serialize(object? value)
        {
            try
            {
                return JsonSerializer.Serialize(value, DisplayJsonOptions);
            }
            catch
            {
                return value?.ToString() ?? "null";
            }
        }

        private sealed record PendingToolCall(
        string CallId,
        string RegisteredName,
        string OriginalName,
        string Source,
        string ServerName,
        string? BindingName,
        bool IsInteractive,
        string Arguments,
            DateTimeOffset StartedAt);
    }
}
