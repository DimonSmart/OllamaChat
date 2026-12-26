using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ChatClient.Api.Services.ToDot;

#pragma warning disable MAAI001

namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>
/// FileMemoryProvider appends a repeatable user-role index. MAF 1.29 incremental
/// compaction assumes the previous last message marks an unchanged prefix.
/// Order reference memory before the current request, before compaction, so a
/// repeated index cannot conceal a new task. Native history and roles stay intact.
/// </summary>
internal sealed class ToDotTopicContextProvider : AIContextProvider
{
    protected override ValueTask<AIContext> InvokingCoreAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        var input = context.AIContext;
        return ValueTask.FromResult(new AIContext
        {
            Instructions = input.Instructions,
            Messages = input.Messages is null ? null : Project(input.Messages.ToArray()),
            Tools = input.Tools
        });
    }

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
}
