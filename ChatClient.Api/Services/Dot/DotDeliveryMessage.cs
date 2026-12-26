using ChatClient.Domain.Models;
using Microsoft.Extensions.AI;

namespace ChatClient.Api.Services.Dot;

internal sealed record DotDeliveryMessage(DotDeliveryMetadata Metadata, string Content)
{
    internal string ModelText => DotDeliveryText.ModelText(Metadata, Content);
}

internal static class DotDeliveryText
{
    private const string KindKey = "ollamachat.dot.delivery-kind";
    private const string TaskKey = "ollamachat.dot.task-id";

    internal static string ModelText(DotDeliveryMetadata? metadata, string content)
    {
        if (metadata is null) return content;
        if (metadata.Kind == DotDeliveryKind.Request)
            return $"[Dot task {metadata.TaskId:D}] Topic: {metadata.Topic}\nDelegated request: {content}" +
                (string.IsNullOrWhiteSpace(metadata.OriginalUserMessage) || metadata.OriginalUserMessage == content
                    ? "" : $"\nOriginal user message (use only the part relevant to this topic):\n{metadata.OriginalUserMessage}");
        return $"[Dot task result {metadata.TaskId:D}] Topic: {metadata.Topic}\nDelegated request: {metadata.DelegatedRequest}\n" +
            (string.IsNullOrWhiteSpace(metadata.OriginalUserMessage) || metadata.OriginalUserMessage == metadata.DelegatedRequest
                ? "" : $"Original user message: {metadata.OriginalUserMessage}\n") +
            (metadata.Kind == DotDeliveryKind.Failed ? $"Failed: {content}" : $"Result:\n{content}");
    }

    internal static void Tag(ChatMessage message, DotDeliveryMetadata? metadata)
    {
        if (metadata is null) return;
        message.AdditionalProperties ??= new AdditionalPropertiesDictionary();
        message.AdditionalProperties[KindKey] = metadata.Kind.ToString();
        message.AdditionalProperties[TaskKey] = metadata.TaskId.ToString("D");
    }

    internal static bool IsResult(ChatMessage message) =>
        message.Role == ChatRole.User &&
        message.AdditionalProperties?.TryGetValue(KindKey, out var kind) == true &&
        kind?.ToString() is nameof(DotDeliveryKind.Result) or nameof(DotDeliveryKind.Failed) &&
        message.AdditionalProperties.TryGetValue(TaskKey, out var id) && Guid.TryParse(id?.ToString(), out _);
}
