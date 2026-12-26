using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services.ToDot;
using ChatClient.Domain.Models;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using Moq;

#pragma warning disable MAAI001

namespace ChatClient.Tests;

public sealed class ToDotCompactionContextTests
{
    [Fact]
    public async Task RepeatedNativeMemoryIndex_CurrentRequestIsPreservedBeforeCompaction()
    {
        var token = TestContext.Current.CancellationToken;
        var agent = new HarnessAgent(Mock.Of<IChatClient>(), new HarnessAgentOptions
        {
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true
        });
        AgentSession session = await agent.CreateSessionAsync(token);
        var compaction = new CompactionProvider(new ContextWindowCompactionStrategy(16000, 2000));
        var projection = new ToDotTopicContextProvider();
        ChatMessage Memory() => new ChatMessage(ChatRole.User, "unchanged file memory index")
            .WithAgentRequestMessageSource(AgentRequestMessageSourceType.AIContextProvider, typeof(FileMemoryProvider).FullName!);
        async Task<AIContext> Invoke(AgentSession currentSession, params ChatMessage[] messages)
        {
            var context = await projection.InvokingAsync(new AIContextProvider.InvokingContext(agent, currentSession,
                new AIContext { Messages = messages }), token);
            return await compaction.InvokingAsync(new AIContextProvider.InvokingContext(agent, currentSession, context), token);
        }
        var first = new ChatMessage(ChatRole.User, "first request") { MessageId = "first" };
        var next = new ChatMessage(ChatRole.User, "new task after restore") { MessageId = "next" };
        ToDotDeliveryText.Tag(next, new ToDotDeliveryMetadata(Guid.NewGuid(), ToDotDeliveryKind.Request, "Test"));
        await Invoke(session, first, Memory());
        var checkpoint = await agent.SerializeSessionAsync(session, cancellationToken: token);
        session = await agent.DeserializeSessionAsync(checkpoint, cancellationToken: token);
        var actual = await Invoke(session, first, new ChatMessage(ChatRole.Assistant, "first answer"), next, Memory());
        Assert.Single(actual.Messages!, m => m.MessageId == next.MessageId && ToDotDeliveryText.IsRequest(m));
        ToDotTopicContextChatClient.RequireCurrentRequest(actual.Messages!.ToArray(), [next]);
    }

    [Fact]
    public void MissingDelegatedInputFailsBeforeCallingModel()
    {
        var previous = new ChatMessage(ChatRole.User, "previous") { MessageId = "previous" };
        var current = new ChatMessage(ChatRole.User, "current") { MessageId = "current" };
        ToDotDeliveryText.Tag(previous, new ToDotDeliveryMetadata(Guid.NewGuid(), ToDotDeliveryKind.Request, "Test"));
        ToDotDeliveryText.Tag(current, new ToDotDeliveryMetadata(Guid.NewGuid(), ToDotDeliveryKind.Request, "Test"));
        Assert.Throws<InvalidOperationException>(() => ToDotTopicContextChatClient.RequireCurrentRequest([previous], [current]));
        ToDotTopicContextChatClient.RequireCurrentRequest([previous, current], [current]);
        ToDotTopicContextChatClient.RequireCurrentRequest([previous], [new ChatMessage(ChatRole.User, "ordinary")]);
    }
}
