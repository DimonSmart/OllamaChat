using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>Owned by one root runtime; only a direct chat supplies live marks.</summary>
internal sealed class ContextMarkProjectionSource
{
    public Func<IReadOnlyList<ChatContextMarkInfo>>? GetMarks { get; set; }
    public string? LastAssistantMessageId { get; set; }
}

/// <summary>Projects active mark annotations onto outgoing model messages without changing native history.</summary>
internal sealed class ContextMarksChatClient(IChatClient inner, ContextMarkProjectionSource source)
    : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(Project(messages, source.GetMarks?.Invoke() ?? []), options, cancellationToken);
        if (source.GetMarks is not null)
            source.LastAssistantMessageId = response.Messages.LastOrDefault(m => m.Role == ChatRole.Assistant)?.MessageId;
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        string? lastId = null;
        await foreach (var update in base.GetStreamingResponseAsync(Project(messages, source.GetMarks?.Invoke() ?? []), options, cancellationToken))
        {
            if (!string.IsNullOrEmpty(update.MessageId))
                lastId = update.MessageId;
            yield return update;
        }
        if (source.GetMarks is not null)
            source.LastAssistantMessageId = lastId;
    }

    internal static IReadOnlyList<ChatMessage> Project(IEnumerable<ChatMessage> messages, IReadOnlyList<ChatContextMarkInfo> marks)
    {
        var input = messages as IReadOnlyList<ChatMessage> ?? messages.ToArray();
        if (marks.Count == 0)
            return input;
        var result = input.ToList();
        List<string> outside = [];
        foreach (var mark in marks)
        {
            var tag = "[Context mark " + JsonSerializer.Serialize(new
            {
                name = mark.Name,
                gotoCount = mark.GotoCount,
                hasNewerInput = mark.HasNewerInput,
                snapshot = "end of marked turn"
            }) + "]";
            var index = -1;
            if (mark.NativeAssistantMessageId is { } assistantId)
                index = result.FindLastIndex(m => m.Role == ChatRole.Assistant && m.MessageId == assistantId);
            if (index < 0 && mark.NativeInputMessageId is { } inputId)
            {
                var start = result.FindIndex(m => m.Role == ChatRole.User && m.MessageId == inputId);
                if (start >= 0)
                {
                    index = start;
                    for (int i = start + 1; i < result.Count && result[i].Role != ChatRole.User; i++)
                        if (result[i].Role == ChatRole.Assistant && result[i].Contents.OfType<TextContent>().Any())
                            index = i;
                }
            }
            if (index >= 0)
                result[index] = Annotate(result[index], tag);
            else
                outside.Add(tag);
        }
        if (outside.Count > 0)
        {
            var overview = "Active context marks outside the visible history (available for rewind):\n" + string.Join("\n", outside);
            var system = result.FindIndex(m => m.Role == ChatRole.System);
            if (system >= 0)
                result[system] = Annotate(result[system], overview);
            else
                result.Insert(0, new ChatMessage(ChatRole.System, overview));
        }
        return result;
    }

    private static ChatMessage Annotate(ChatMessage original, string tag)
    {
        var copy = original.Clone();
        // Preserve the usual single text part (many OpenAI-compatible providers expect a string).
        var contents = original.Contents.ToList();
        var lastText = contents.FindLastIndex(c => c is TextContent);
        if (lastText >= 0 && contents[lastText] is TextContent text)
        {
            contents[lastText] = new TextContent(text.Text + "\n" + tag)
            {
                AdditionalProperties = text.AdditionalProperties,
                Annotations = text.Annotations
            };
        }
        else
        {
            contents.Add(new TextContent("\n" + tag));
        }
        copy.Contents = contents;
        // A provider-native raw representation may bypass the projected contents.
        copy.RawRepresentation = null;
        return copy;
    }
}
