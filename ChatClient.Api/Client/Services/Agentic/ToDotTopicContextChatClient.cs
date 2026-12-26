using Microsoft.Agents.AI;
using ChatClient.Api.Services.ToDot;
using Microsoft.Extensions.AI;

namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>
/// MAF 1.29 appends its file-memory index as an AIContextProvider user message.
/// Keep the genuine current topic request after that reference material at the
/// model boundary, without changing native history or elevating memory to system authority.
/// </summary>
internal sealed class ToDotTopicContextChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    internal static IReadOnlyList<ChatMessage> Project(IReadOnlyList<ChatMessage> input)
    {
        // The SDK stamps the actual current user as ChatHistory after a tool loop.
        // Both external and historical conversation users are genuine, unlike provider data.
        var current = -1;
        for (var i = 0; i < input.Count; i++)
        {
            var message = input[i];
            if (message.Role == ChatRole.User && message.GetAgentRequestMessageSourceType() != AgentRequestMessageSourceType.AIContextProvider)
                current = i;
        }

        if (current < 0)
            return input;
        // A tool loop may stamp the current delegated request as ChatHistory.
        // Require its trusted host request tag before moving context in that case;
        // an unrelated historical user is not the current external task.
        if (input[current].GetAgentRequestMessageSourceType() == AgentRequestMessageSourceType.ChatHistory &&
            !ToDotDeliveryText.IsRequest(input[current]))
            return input;

        List<ChatMessage> memory = [];
        for (var i = current + 1; i < input.Count; i++)
        {
            if (IsMemoryIndex(input[i]))
                memory.Add(input[i]);
        }

        if (memory.Count == 0)
            return input;

        List<ChatMessage> projected = new(input.Count);
        for (var i = 0; i < input.Count; i++)
        {
            if (i == current)
                projected.AddRange(memory);
            if (i <= current || !IsMemoryIndex(input[i]))
                projected.Add(input[i]);
        }
        return projected;
    }

    private static bool IsMemoryIndex(ChatMessage message) =>
        message.Role == ChatRole.User &&
        message.GetAgentRequestMessageSourceType() == AgentRequestMessageSourceType.AIContextProvider &&
        string.Equals(message.GetAgentRequestMessageSourceId(), typeof(FileMemoryProvider).FullName, StringComparison.Ordinal);

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(Project(messages as IReadOnlyList<ChatMessage> ?? messages.ToArray()), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(Project(messages as IReadOnlyList<ChatMessage> ?? messages.ToArray()), options, cancellationToken);
}
