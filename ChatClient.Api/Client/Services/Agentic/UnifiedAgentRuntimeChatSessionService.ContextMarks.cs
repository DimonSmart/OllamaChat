using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace ChatClient.Api.Client.Services.Agentic;

public sealed partial class UnifiedAgentRuntimeChatSessionService
{
    private readonly ChatContextMarks _contextMarks = new();

    public IReadOnlyList<ChatContextMarkInfo> ListContextMarks()
    {
        lock (_lifecycleLock)
            return _contextMarks.List();
    }

    public ChatContextOperation RequestContextOperation(ChatContextOperationKind kind, string name)
    {
        lock (_lifecycleLock)
        {
            if (_parameters?.RuntimeReference?.Kind != AgentDefinitionKind.SavedAgent ||
                _directConversation?.Session is null || _activeSteeringRunId is null ||
                !IsAnswering || _resetting || RequiresReset || PendingToolApproval is not null || _pendingSteering.Count != 0)
                throw new InvalidOperationException("A running direct chat with no pending approval is required.");
            return _contextMarks.Request(kind, name);
        }
    }

    // Only the owning turn invokes this after the streaming enumerator and Steering admission close.
    private async Task FinalizeContextOperationAsync(long generation, string? nativeAssistantMessageId, Guid? finalMessageId, string? nativeInputId)
    {
        ChatContextOperation? operation;
        lock (_lifecycleLock)
            operation = _contextMarks.Pending;
        if (operation is null)
            return;
        string message;
        ChatContextMarkEvent? markEvent = null;
        var messages = GetMessageSnapshot();
        var anchorId = finalMessageId ?? messages.LastOrDefault(m => (m.Role is AppChatRole.Assistant or AppChatRole.User) && !m.IsStreaming)?.Id;
        try
        {
            var conversation = _directConversation ?? throw new InvalidOperationException("No direct agent.");
            var agent = conversation.Runtime.Agent;
            var session = conversation.Session ?? throw new InvalidOperationException("No stable session.");
            var token = _cancellationTokenSource?.Token ?? CancellationToken.None;
            token.ThrowIfCancellationRequested();
            lock (_lifecycleLock)
            {
                if (_resetting || RequiresReset || PendingToolApproval is not null ||
                    !_contextMarks.CanCommit(operation))
                    throw new InvalidOperationException("Context operation is no longer safe.");
            }
            EnsureNoIncompleteBackgroundTasks(agent, session, "marked or rewound");
            // Native Steering can retain an undelivered message at a turn boundary.
            // Never replace a session which still contains accepted input awaiting the model.
            if (agent.GetService<MessageInjectingChatClient>() is { } injector &&
                (await injector.GetPendingMessagesAsync(session, token)).Count != 0)
                throw new InvalidOperationException("The native session has undelivered input.");

            if (operation.Kind == ChatContextOperationKind.Mark)
            {
                var snapshot = await agent.SerializeSessionAsync(session, cancellationToken: token);
                lock (_lifecycleLock)
                {
                    if (_resetting || generation != _generation || token.IsCancellationRequested)
                        throw new InvalidOperationException("Context operation was canceled.");
                    var mark = _contextMarks.CommitMark(operation, snapshot, anchorId, nativeInputId, nativeAssistantMessageId);
                    markEvent = new(mark.Name, mark.CreatedAtUtc, mark.GotoCount, IsRewind: false, TranscriptMessageId: anchorId);
                }
                message = $"Context mark saved: {operation.Name}";
            }
            else
            {
                ChatContextMark mark;
                lock (_lifecycleLock)
                    mark = _contextMarks.GetMark(operation.Name);
                var restored = await agent.DeserializeSessionAsync(mark.Session, cancellationToken: token);
                lock (_lifecycleLock)
                {
                    if (_resetting || generation != _generation || token.IsCancellationRequested ||
                        !_contextMarks.CanCommit(operation))
                        throw new InvalidOperationException("A newer instruction or cancellation protected the context.");
                    if (!ReferenceEquals(_directConversation, conversation))
                        throw new InvalidOperationException("The direct session was replaced.");
                    var updated = _contextMarks.CommitRewind(operation);
                    _directConversation = conversation with { Session = restored };
                    markEvent = new(updated.Name, updated.CreatedAtUtc, updated.GotoCount, IsRewind: true, TranscriptMessageId: anchorId);
                }
                message = $"Context rewound to {markEvent.Name}. The transcript and external actions are preserved. GOTO count: {markEvent.GotoCount}.";
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Context operation {Kind} {Name} could not be applied.", operation.Kind, operation.Name);
            message = $"Context operation not applied: {operation.Name}. {ex.Message}";
        }
        finally
        {
            lock (_lifecycleLock)
                _contextMarks.ClearPending();
        }
        if (generation == Interlocked.Read(ref _generation) && !_resetting)
        {
            await AddMessageAsync(new AppChatMessage(message, DateTime.Now, AppChatRole.System, agentName: "Context")
            { ContextMarkEvent = markEvent });
            Notify(SessionStateChanged);
        }
    }
}
