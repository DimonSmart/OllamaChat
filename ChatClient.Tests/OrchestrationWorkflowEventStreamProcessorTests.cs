using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Domain.Models;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatClient.Tests;

public sealed class OrchestrationWorkflowEventStreamProcessorTests
{
    [Fact]
    public async Task FinalizeActiveStreamsAsync_PreservesEachParticipantsContentWithoutStatistics()
    {
        var bridge = new AgenticChatEngineStreamingBridge();
        var processor = new OrchestrationWorkflowEventStreamProcessor(
            bridge,
            new HarnessResponseEventProjector(
                NullLogger<HarnessResponseEventProjector>.Instance));
        var first = bridge.Create("writer", "Writer");
        var second = bridge.Create("reviewer", "Reviewer");
        bridge.Append(first, "Draft response");
        bridge.Append(second, "Review response");
        var messages = new List<IAppChatMessage> { first, second };
        var context = CreateContext(messages, new Dictionary<Guid, StreamingAppChatMessage>
        {
            [first.Id] = first,
            [second.Id] = second
        });
        var completedMessages = new List<OrchestrationCompletedAssistantMessage>();

        await processor.FinalizeActiveStreamsAsync(context, completedMessages);

        Assert.Collection(messages,
            message => AssertFinalMessage(message, "Draft response", "writer", "Writer"),
            message => AssertFinalMessage(message, "Review response", "reviewer", "Reviewer"));
        Assert.Equal(2, completedMessages.Count);
    }

    [Fact]
    public async Task FinalizeActiveStreamsAsync_DoesNotCompleteEmptyStream()
    {
        var bridge = new AgenticChatEngineStreamingBridge();
        var processor = new OrchestrationWorkflowEventStreamProcessor(
            bridge,
            new HarnessResponseEventProjector(
                NullLogger<HarnessResponseEventProjector>.Instance));
        var stream = bridge.Create("host", "Host");
        var activeStreams = new Dictionary<Guid, StreamingAppChatMessage>
        {
            [stream.Id] = stream
        };
        var messages = new List<IAppChatMessage> { stream };
        var completedMessages = new List<OrchestrationCompletedAssistantMessage>();

        await processor.FinalizeActiveStreamsAsync(
            CreateContext(messages, activeStreams),
            completedMessages);

        Assert.Empty(completedMessages);
        Assert.Empty(activeStreams);
        var finalized = Assert.IsType<AppChatMessage>(Assert.Single(messages));
        Assert.Equal(string.Empty, finalized.Content);
        Assert.False(finalized.IsCanceled);
    }

    [Fact]
    public async Task DrainAsync_UsesNativeExecutorIdentityRatherThanMessageOrder()
    {
        var processor = new OrchestrationWorkflowEventStreamProcessor(
            new AgenticChatEngineStreamingBridge(),
            new HarnessResponseEventProjector(NullLogger<HarnessResponseEventProjector>.Instance));
        var messages = new List<IAppChatMessage>();
        var context = CreateContext(messages,
            new Dictionary<Guid, StreamingAppChatMessage>(),
            new Dictionary<string, string> { ["reviewer_executor"] = "reviewer", ["writer_executor"] = "writer" });
        var completed = new List<OrchestrationCompletedAssistantMessage>();

        static async IAsyncEnumerable<WorkflowEvent> Events()
        {
            await Task.Yield();
            // Deliberately reverse the expected schedule and omit agent names.
            var update = new AgentResponseUpdate(ChatRole.Assistant, "Review first");
            var responseEvent = new AgentResponseUpdateEvent("reviewer_executor", update);
            Assert.Equal("reviewer_executor", update.AdditionalProperties![WorkflowAgentAdditionalProperties.ExecutorId]);
            yield return responseEvent;
            yield return new AgentResponseUpdateEvent("writer_executor", new AgentResponseUpdate(ChatRole.Assistant, "Draft second"));
            yield return new AgentResponseUpdateEvent("unknown_executor", new AgentResponseUpdate(ChatRole.Assistant, "Unknown source"));
        }

        await processor.DrainAsync(Events(), context, [], completed, TestContext.Current.CancellationToken);
        await processor.FinalizeActiveStreamsAsync(context, completed);
        Assert.Collection(messages,
            m => AssertFinalMessage(m, "Review first", "reviewer", "Reviewer"),
            m => AssertFinalMessage(m, "Draft second", "writer", "Writer"),
            m => { Assert.Equal("Unknown source", m.Content); Assert.Null(m.AgentId); });
    }

    [Fact]
    public async Task DrainAsync_UsesNativeFinalResponseExecutorEvenForIdenticalDisplayNames()
    {
        var processor = new OrchestrationWorkflowEventStreamProcessor(
            new AgenticChatEngineStreamingBridge(),
            new HarnessResponseEventProjector(NullLogger<HarnessResponseEventProjector>.Instance));
        var messages = new List<IAppChatMessage>();
        var context = CreateContext(messages, new Dictionary<Guid, StreamingAppChatMessage>(),
            new Dictionary<string, string> { ["first_executor"] = "first", ["second_executor"] = "second" },
            new Dictionary<string, string> { ["first"] = "Reviewer", ["second"] = "Reviewer" });
        var completed = new List<OrchestrationCompletedAssistantMessage>();
        static async IAsyncEnumerable<WorkflowEvent> Events()
        {
            await Task.Yield();
            yield return new AgentResponseEvent("second_executor", new AgentResponse([
                new ChatMessage(ChatRole.Assistant, "Second result") { AuthorName = "Reviewer" }
            ]));
            yield return new AgentResponseEvent("first_executor", new AgentResponse([
                new ChatMessage(ChatRole.Assistant, "First result") { AuthorName = "Reviewer" }
            ]));
        }
        await processor.DrainAsync(Events(), context, [], completed, TestContext.Current.CancellationToken);
        Assert.Collection(messages,
            m => AssertFinalMessage(m, "Second result", "second", "Reviewer"),
            m => AssertFinalMessage(m, "First result", "first", "Reviewer"));
    }

    [Fact]
    public async Task DrainAsync_DoesNotGuessIdentityForAmbiguousLegacyAuthorName()
    {
        var processor = new OrchestrationWorkflowEventStreamProcessor(
            new AgenticChatEngineStreamingBridge(),
            new HarnessResponseEventProjector(NullLogger<HarnessResponseEventProjector>.Instance));
        var messages = new List<IAppChatMessage>();
        var context = CreateContext(messages, new Dictionary<Guid, StreamingAppChatMessage>(),
            new Dictionary<string, string> { ["first_executor"] = "first", ["second_executor"] = "second" },
            new Dictionary<string, string> { ["first"] = "Reviewer", ["second"] = "Reviewer" });
        var completed = new List<OrchestrationCompletedAssistantMessage>();
        static async IAsyncEnumerable<WorkflowEvent> Events()
        {
            await Task.Yield();
            yield return new WorkflowOutputEvent(new List<ChatMessage>
            {
                new(ChatRole.Assistant, "Unattributed result") { AuthorName = "Reviewer" }
            }, "aggregate");
        }
        await processor.DrainAsync(Events(), context, [], completed, TestContext.Current.CancellationToken);
        var message = Assert.Single(messages);
        Assert.Null(message.AgentId);
        Assert.Equal("Reviewer", message.AgentName);
        Assert.Null(Assert.Single(completed).SpeakerId);
    }

    private static OrchestrationWorkflowEventStreamContext CreateContext(
        List<IAppChatMessage> messages,
        IDictionary<Guid, StreamingAppChatMessage> activeStreams,
        IReadOnlyDictionary<string, string>? agentIdsByExecutorId = null,
        IReadOnlyDictionary<string, string>? agentNamesById = null) => new()
        {
            ModelName = "test-model",
            Messages = messages,
            ActiveStreams = activeStreams,
            AgentIdsByExecutorId = agentIdsByExecutorId ?? new Dictionary<string, string>(),
            AgentNamesById = agentNamesById ?? new Dictionary<string, string>
            {
                ["writer"] = "Writer",
                ["reviewer"] = "Reviewer",
                ["host"] = "Host"
            },
            AddMessageAsync = message =>
            {
                messages.Add(message);
                return Task.CompletedTask;
            },
            ReplaceMessage = (source, replacement) =>
            {
                var index = messages.IndexOf(source);
                messages[index] = replacement;
            },
            NotifyMessageUpdatedAsync = (_, _) => Task.CompletedTask
        };

    private static void AssertFinalMessage(
        IAppChatMessage message,
        string content,
        string agentId,
        string agentName)
    {
        Assert.Equal(content, message.Content);
        Assert.True(string.IsNullOrEmpty(message.Statistics));
        Assert.NotEqual(message.Content, message.Statistics);
        Assert.Equal(agentId, message.AgentId);
        Assert.Equal(agentName, message.AgentName);
    }
}
