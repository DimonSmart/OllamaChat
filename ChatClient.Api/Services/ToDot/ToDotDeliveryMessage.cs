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

    internal static bool IsRequest(ChatMessage message) => ReadDeliveryKind(message) == ToDotDeliveryKind.Request;

    internal static bool IsResult(ChatMessage message) => ResultKind(message) is not null;

    internal static ToDotDeliveryKind? ResultKind(ChatMessage message) => ReadDeliveryKind(message) switch
    {
        ToDotDeliveryKind.Result => ToDotDeliveryKind.Result,
        ToDotDeliveryKind.Failed => ToDotDeliveryKind.Failed,
        _ => null
    };

    private static ToDotDeliveryKind? ReadDeliveryKind(ChatMessage message) =>
        message.Role != ChatRole.User ? null :
            ReadTag(message, KindKey, TaskKey) ?? ReadTag(message, LegacyKindKey, LegacyTaskKey);

    private static ToDotDeliveryKind? ReadTag(ChatMessage message, string kindKey, string taskKey)
    {
        if (message.AdditionalProperties?.TryGetValue(kindKey, out var kind) != true ||
            !message.AdditionalProperties.TryGetValue(taskKey, out var id) || !Guid.TryParse(id?.ToString(), out _))
            return null;
        return kind?.ToString() switch
        {
            nameof(ToDotDeliveryKind.Request) => ToDotDeliveryKind.Request,
            nameof(ToDotDeliveryKind.Result) => ToDotDeliveryKind.Result,
            nameof(ToDotDeliveryKind.Failed) => ToDotDeliveryKind.Failed,
            _ => null
        };
    }

    internal static string? LegacyTruncation(string? text)
    {
        const string suffix = "[Result truncated for ToDot context; the full answer is in the topic chat.]";
        return text?.EndsWith(suffix, StringComparison.Ordinal) == true
            ? text[..^suffix.Length] + "[Result truncated for Dot context; the full answer is in the topic chat.]"
            : text;
    }
}
