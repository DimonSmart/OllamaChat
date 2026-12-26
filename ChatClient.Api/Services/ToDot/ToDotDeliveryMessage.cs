using ChatClient.Domain.Models;
using Microsoft.Extensions.AI;

namespace ChatClient.Api.Services.ToDot;

internal sealed record ToDotDeliveryMessage(ToDotDeliveryMetadata Metadata, string Content)
{
    internal string ModelText => ToDotDeliveryText.ModelText(Metadata, Content);

    // Recovery of an untyped pre-rename delivery must compare its exact original envelope.
    internal string LegacyModelText => ToDotDeliveryText.ModelText(Metadata with
    {
        EnvelopeVersion = ToDotDeliveryMetadata.LegacyEnvelopeVersion,
        OriginalUserMessage = ToDotDeliveryText.LegacyTruncation(Metadata.OriginalUserMessage)
    }, ToDotDeliveryText.LegacyTruncation(Content)!);
}

internal static class ToDotDeliveryText
{
    private const string KindKey = "ollamachat.todot.delivery-kind";
    private const string TaskKey = "ollamachat.todot.task-id";
    private const string LegacyKindKey = "ollamachat.dot.delivery-kind";
    private const string LegacyTaskKey = "ollamachat.dot.task-id";

    internal static string ModelText(ToDotDeliveryMetadata? metadata, string content)
    {
        if (metadata is null)
            return content;
        // The historical envelope is part of the source hash in existing Dreaming manifests.
        var brand = metadata.EnvelopeVersion == ToDotDeliveryMetadata.LegacyEnvelopeVersion ? "Dot" : "ToDot";
        if (metadata.Kind == ToDotDeliveryKind.Request)
            return $"[{brand} task {metadata.TaskId:D}] Topic: {metadata.Topic}\nDelegated request: {content}" +
                (string.IsNullOrWhiteSpace(metadata.OriginalUserMessage) || metadata.OriginalUserMessage == content
                    ? "" : $"\nOriginal user message (use only the part relevant to this topic):\n{metadata.OriginalUserMessage}");
        return $"[{brand} task result {metadata.TaskId:D}] Topic: {metadata.Topic}\nDelegated request: {metadata.DelegatedRequest}\n" +
            (string.IsNullOrWhiteSpace(metadata.OriginalUserMessage) || metadata.OriginalUserMessage == metadata.DelegatedRequest
                ? "" : $"Original user message: {metadata.OriginalUserMessage}\n") +
            (metadata.Kind == ToDotDeliveryKind.Failed ? $"Failed: {content}" : $"Result:\n{content}");
    }

    internal static void Tag(ChatMessage message, ToDotDeliveryMetadata? metadata)
    {
        if (metadata is null)
            return;
        message.AdditionalProperties ??= new AdditionalPropertiesDictionary();
        message.AdditionalProperties[KindKey] = metadata.Kind.ToString();
        message.AdditionalProperties[TaskKey] = metadata.TaskId.ToString("D");
    }

    internal static bool IsRequest(ChatMessage message) =>
        message.Role == ChatRole.User &&
        (HasRequestTag(message, KindKey, TaskKey) || HasRequestTag(message, LegacyKindKey, LegacyTaskKey));

    private static bool HasRequestTag(ChatMessage message, string kindKey, string taskKey) =>
        message.AdditionalProperties?.TryGetValue(kindKey, out var kind) == true &&
        kind?.ToString() == nameof(ToDotDeliveryKind.Request) &&
        message.AdditionalProperties.TryGetValue(taskKey, out var id) && Guid.TryParse(id?.ToString(), out _);

    internal static bool IsResult(ChatMessage message) =>
        message.Role == ChatRole.User &&
        (HasResultTag(message, KindKey, TaskKey) || HasResultTag(message, LegacyKindKey, LegacyTaskKey));

    private static bool HasResultTag(ChatMessage message, string kindKey, string taskKey) =>
        message.AdditionalProperties?.TryGetValue(kindKey, out var kind) == true &&
        kind?.ToString() is nameof(ToDotDeliveryKind.Result) or nameof(ToDotDeliveryKind.Failed) &&
        message.AdditionalProperties.TryGetValue(taskKey, out var id) && Guid.TryParse(id?.ToString(), out _);

    internal static string? LegacyTruncation(string? text)
    {
        const string suffix = "[Result truncated for ToDot context; the full answer is in the topic chat.]";
        return text?.EndsWith(suffix, StringComparison.Ordinal) == true
            ? text[..^suffix.Length] + "[Result truncated for Dot context; the full answer is in the topic chat.]"
            : text;
    }
}
