using ChatClient.Api.AgentWorkflows;
using ChatClient.Api.AgentWorkflows.Runtime;
using ChatClient.Api.Services.AgentRuntime;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using AppAgentRunContext = ChatClient.Application.Services.AgentRuntime.AgentRunContext;

namespace ChatClient.Tests;

public sealed class AgentRuntimeAIAgentAdapterTests
{
    [Fact]
    public async Task RunStreamingAsync_UsesChildRunIdAsResponseId()
    {
        var parentContext = CreateParentContext();
        var invoker = new StubParticipantInvoker([
            new AgentTextDelta("message-1", "Inner", "hello "),
            new AgentMessageCompleted("message-1", new AgentOutputMessage("Inner", "hello world")),
            new AgentRunCompleted(new AgentRunResult
            {
                FinalMessage = new AgentOutputMessage("Inner", "hello world"),
                FinalMessageId = "message-1"
            })
        ]);
        var adapter = CreateAdapter(parentContext, invoker);

        var updates = await CollectAsync(adapter.RunStreamingAsync("go", cancellationToken: TestContext.Current.CancellationToken));

        Assert.NotNull(invoker.ParentContext);
        Assert.Equal(parentContext.RunId, invoker.ParentContext.RunId);
        Assert.Equal(AgentRuntimeInvocationKind.WorkflowParticipant, invoker.Request!.InvocationKind);
        Assert.All(updates, update => Assert.NotEqual(parentContext.RunId, update.ResponseId));
    }

    [Fact]
    public async Task RunStreamingAsync_PreservesNativeIdentityInParticipantInput()
    {
        var invoker = new StubParticipantInvoker([new AgentRunCompleted(new AgentRunResult
        {
            FinalMessage = new AgentOutputMessage("Inner", "opened"),
            FinalMessageId = "message-1"
        })]);
        var adapter = CreateAdapter(CreateParentContext(), invoker);
        var input = new ChatMessage(ChatRole.Assistant, "previous answer")
        {
            AuthorName = "Reviewer",
            MessageId = "previous-message",
            AdditionalProperties = new() { ["executorId"] = "reviewer-executor" }
        };
        await CollectAsync(adapter.RunStreamingAsync([input], cancellationToken: TestContext.Current.CancellationToken));
        var passed = Assert.Single(invoker.Request!.Messages);
        Assert.Equal(input.AuthorName, passed.AuthorName);
        Assert.Equal(input.MessageId, passed.MessageId);
        Assert.Equal("reviewer-executor", passed.AdditionalProperties!["executorId"]);
    }

    [Fact]
    public async Task RunStreamingAsync_EmptyWorkflowTurnIsExplicitParticipantInvocation()
    {
        var invoker = new StubParticipantInvoker([
            new AgentRunCompleted(new AgentRunResult
            {
                FinalMessage = new AgentOutputMessage("Inner", "opened"),
                FinalMessageId = "message-1"
            })
        ]);
        var adapter = CreateAdapter(CreateParentContext(), invoker);

        await CollectAsync(adapter.RunStreamingAsync(
            Array.Empty<ChatMessage>(),
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.NotNull(invoker.Request);
        Assert.Empty(invoker.Request.Messages);
        Assert.Equal(AgentRuntimeInvocationKind.WorkflowParticipant, invoker.Request.InvocationKind);
    }

    [Fact]
    public async Task RunStreamingAsync_ThrowsAgentRunFailedExceptionWithoutRewritingError()
    {
        var error = new AgentRunError(
            "workflow_cycle_detected",
            "cycle",
            false)
        {
            Metadata = new Dictionary<string, string>
            {
                ["participant.id"] = "inner",
                ["definition.stack"] = "outer > inner"
            }
        };
        var adapter = CreateAdapter(
            CreateParentContext(),
            new StubParticipantInvoker([new AgentRunFailed(error)]));

        var exception = await Assert.ThrowsAsync<AgentRunFailedException>(() =>
            CollectAsync(adapter.RunStreamingAsync("go", cancellationToken: TestContext.Current.CancellationToken)));

        Assert.Same(error, exception.Error);
        Assert.Equal("workflow_cycle_detected", exception.Error.Code);
        Assert.False(exception.Error.IsRetryable);
        Assert.Equal("inner", exception.Error.Metadata["participant.id"]);
        Assert.Equal("outer > inner", exception.Error.Metadata["definition.stack"]);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task RunStreamingAsync_EmitsFinalTextExactlyOnce(
        bool includesDelta,
        bool includesMessageCompleted)
    {
        var events = new List<AgentRunEvent>();
        if (includesDelta)
        {
            events.Add(new AgentTextDelta("message-1", "Inner", "hello "));
        }

        if (includesMessageCompleted)
        {
            events.Add(new AgentMessageCompleted("message-1", new AgentOutputMessage("Inner", "hello world")));
        }

        events.Add(new AgentRunCompleted(new AgentRunResult
        {
            FinalMessage = new AgentOutputMessage("Inner", "hello world"),
            FinalMessageId = "message-1"
        }));

        var updates = await CollectAsync(CreateAdapter(
            CreateParentContext(),
            new StubParticipantInvoker(events)).RunStreamingAsync("go", cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("hello world", string.Concat(updates.Select(static update => update.Text)));
    }

    private static AgentRuntimeAIAgentAdapter CreateAdapter(
        AppAgentRunContext parentContext,
        IWorkflowParticipantInvoker invoker)
    {
        var participant = new WorkflowRuntimeParticipant
        {
            Id = "inner",
            DisplayName = "Inner",
            Summary = "Nested participant",
            RuntimeKind = AgentRuntimeKind.WorkflowAgent,
            Source = new ReferencedParticipantSource(new AgentDefinitionReference(
                AgentDefinitionKind.SavedWorkflow,
                "inner-workflow"))
        };

        return new AgentRuntimeAIAgentAdapter(
            participant,
            new AgentRuntimeCreationContext
            {
                Configuration = new AppChatConfiguration("model", [])
            },
            parentContext,
            invoker);
    }

    private static AppAgentRunContext CreateParentContext() =>
        new()
        {
            RunId = "outer-run",
            DefinitionStack =
            [
                new AgentRunFrame
                {
                    Definition = new AgentDefinitionReference(
                        AgentDefinitionKind.SavedWorkflow,
                        "outer-workflow"),
                    DisplayName = "Outer"
                }
            ]
        };

    private static async Task<List<AgentResponseUpdate>> CollectAsync(
        IAsyncEnumerable<AgentResponseUpdate> updates)
    {
        var result = new List<AgentResponseUpdate>();
        await foreach (var update in updates)
        {
            result.Add(update);
        }

        return result;
    }

    private sealed class StubParticipantInvoker(
        IReadOnlyList<AgentRunEvent> events) : IWorkflowParticipantInvoker
    {
        public AppAgentRunContext? ParentContext { get; private set; }

        public AgentRuntimeRunRequest? Request { get; private set; }

        public async IAsyncEnumerable<AgentRunEvent> InvokeAsync(
            ResolvedWorkflowParticipant participant,
            AgentRuntimeRunRequest request,
            AgentRuntimeCreationContext creationContext,
            AppAgentRunContext parentContext,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ParentContext = parentContext;
            Request = request;
            foreach (var runEvent in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return runEvent;
            }
        }
    }

    private sealed class NonExecutableRuntime : IAgentRuntime
    {
        public AgentRuntimeDescriptor Descriptor { get; } =
            new("inner", "Inner", string.Empty, AgentRuntimeKind.WorkflowAgent);

        public IAsyncEnumerable<AgentRunEvent> RunAsync(
            AgentRuntimeRunRequest request,
            AppAgentRunContext context,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
