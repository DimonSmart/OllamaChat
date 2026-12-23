using System.ClientModel.Primitives;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI.Chat;

namespace ChatClient.Api.Services;

/// <summary>Adapts the optional OpenAI-compatible reasoning_content extension to AI content.</summary>
public sealed class ProviderReasoningChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
        {
            if (!update.Contents.OfType<TextReasoningContent>().Any() &&
                update.RawRepresentation is StreamingChatCompletionUpdate raw &&
                ExtractReasoning(raw, "delta") is { Length: > 0 } reasoning)
            {
                update.Contents.Insert(0, new TextReasoningContent(reasoning));
            }
            yield return update;
        }
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        if (response.RawRepresentation is ChatCompletion raw &&
            response.Messages.Count == 1 && !response.Messages[0].Contents.OfType<TextReasoningContent>().Any() &&
            ExtractReasoning(raw, "message") is { Length: > 0 } reasoning)
        {
            response.Messages[0].Contents.Insert(0, new TextReasoningContent(reasoning));
        }
        return response;
    }

    internal static string? ExtractReasoning(object raw, string section)
    {
        // The SDK retains unknown JSON fields in its round-trip representation.
        // Do not infer reasoning from token counts or from ordinary answer text.
        try
        {
            using var json = JsonDocument.Parse(ModelReaderWriter.Write(raw, ModelReaderWriterOptions.Json).ToMemory());
            if (json.RootElement.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty(section, out var item) &&
                item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("reasoning_content", out var text) &&
                text.ValueKind == JsonValueKind.String)
                return text.GetString();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException)
        {
            // Optional provider metadata must never interrupt a valid answer.
        }
        return null;
    }
}
