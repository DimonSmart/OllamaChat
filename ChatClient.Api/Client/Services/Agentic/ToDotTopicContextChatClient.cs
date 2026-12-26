using Microsoft.Agents.AI;
using ChatClient.Api.Services.ToDot;
using Microsoft.Extensions.AI;

#pragma warning disable MAAI001

namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>Fail a delegated operation if a native context provider loses its current request.</summary>
internal sealed class ToDotTopicContextChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    internal static void RequireCurrentRequest(IReadOnlyList<ChatMessage> input, IEnumerable<ChatMessage>? original)
    {
        var expected = original?.LastOrDefault(ToDotDeliveryText.IsRequest);
        if (expected is not null && (string.IsNullOrEmpty(expected.MessageId) ||
            !input.Any(m => ToDotDeliveryText.IsRequest(m) && m.MessageId == expected.MessageId)))
            throw new InvalidOperationException("The current ToDot task is missing from the model context. No model call was made.");
    }

    private static IReadOnlyList<ChatMessage> Checked(IEnumerable<ChatMessage> messages)
    {
        var input = messages as IReadOnlyList<ChatMessage> ?? messages.ToArray();
        RequireCurrentRequest(input, AIAgent.CurrentRunContext?.RequestMessages);
        return input;
    }

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(Checked(messages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(Checked(messages), options, cancellationToken);
}
