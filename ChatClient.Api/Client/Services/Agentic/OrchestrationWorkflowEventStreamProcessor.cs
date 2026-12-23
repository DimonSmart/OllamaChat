using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;
#pragma warning disable MAAI001
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
#pragma warning restore MAAI001

namespace ChatClient.Api.Client.Services.Agentic;

public sealed class OrchestrationWorkflowEventStreamProcessor(
    IChatEngineStreamingBridge streamingBridge,
    HarnessResponseEventProjector responseEventProjector)
{
    private readonly HarnessResponseEventProjector.Projection _responseProjection =
        responseEventProjector.CreateProjection();
    internal IReadOnlyList<OrchestrationDeliveredAssistantMessage> CreateDeliveredAssistantMessagesSnapshot(
        OrchestrationWorkflowEventStreamContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<OrchestrationDeliveredAssistantMessage> deliveredMessages = [];

        foreach (var message in context.Messages)
        {
            if (message.IsStreaming || message.Role != AppChatRole.Assistant)
            {
                continue;
            }

            var content = message.Content?.Trim();
            if (string.IsNullOrWhiteSpace(content))
            {
                continue;
            }

            var speakerId = message.AgentId;
            var speakerName = !string.IsNullOrWhiteSpace(message.AgentName)
                ? message.AgentName
                : ResolveSpeakerName(context, speakerId);

            deliveredMessages.Add(new OrchestrationDeliveredAssistantMessage(content, speakerId, speakerName));
        }

        return deliveredMessages;
    }

    internal async Task<bool> DrainAsync(
        IAsyncEnumerable<WorkflowEvent> workflowEvents,
        OrchestrationWorkflowEventStreamContext context,
        IReadOnlyList<OrchestrationDeliveredAssistantMessage> deliveredAssistantMessages,
        List<OrchestrationCompletedAssistantMessage> completedAssistantMessages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflowEvents);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(deliveredAssistantMessages);
        ArgumentNullException.ThrowIfNull(completedAssistantMessages);

        var assistantOutputObserved = false;

        await foreach (var workflowEvent in workflowEvents.WithCancellation(cancellationToken))
        {
            assistantOutputObserved |= await ProcessWorkflowEventAsync(
                workflowEvent,
                context,
                deliveredAssistantMessages,
                completedAssistantMessages,
                cancellationToken);
        }

        return assistantOutputObserved;
    }

    internal async Task FinalizeActiveStreamsAsync(
        OrchestrationWorkflowEventStreamContext context,
        List<OrchestrationCompletedAssistantMessage> completedAssistantMessages)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(completedAssistantMessages);

        foreach (var stream in context.ActiveStreams.Values.ToList())
        {
            await FinalizeStreamAsync(
                context,
                stream,
                completedAssistantMessages);
        }

        context.ActiveStreams.Clear();
    }

    private async Task<bool> ProcessWorkflowEventAsync(
        WorkflowEvent workflowEvent,
        OrchestrationWorkflowEventStreamContext context,
        IReadOnlyList<OrchestrationDeliveredAssistantMessage> deliveredAssistantMessages,
        List<OrchestrationCompletedAssistantMessage> completedAssistantMessages,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        switch (workflowEvent)
        {
            case AgentResponseUpdateEvent updateEvent:
                var projectedEvents = _responseProjection.Project(
                    updateEvent.Update,
                    new Dictionary<string, AgenticRegisteredTool>(StringComparer.OrdinalIgnoreCase));
                if (projectedEvents.Count == 0)
                {
                    return false;
                }

                var updateText = projectedEvents.OfType<HarnessTextDelta>().Select(static item => item.Text).FirstOrDefault() ?? string.Empty;
                var stream = await GetOrCreateStreamAsync(
                    context,
                    GetNativeExecutorId(updateEvent.Update.AdditionalProperties) ?? updateEvent.ExecutorId,
                    updateText,
                    completedAssistantMessages,
                    cancellationToken);

                foreach (var projectedEvent in projectedEvents)
                {
                    ApplyProjectedEvent(stream, projectedEvent);
                }

                await context.NotifyMessageUpdatedAsync(stream, projectedEvents.Any(static item => item is HarnessToolCallEvent));
                return true;

            case WorkflowOutputEvent outputEvent:
                var assistantMessages = ExtractOutputMessages(outputEvent)
                    .Where(static chatMessage => chatMessage.Role == ChatRole.Assistant)
                    .Where(static chatMessage => !string.IsNullOrWhiteSpace(chatMessage.Text))
                    .ToList();
                if (assistantMessages.Count == 0)
                {
                    return false;
                }

                foreach (var chatMessage in GetUndeliveredOutputMessages(
                             context,
                             assistantMessages,
                             deliveredAssistantMessages,
                             completedAssistantMessages))
                {
                    await PublishCompletedOutputMessageAsync(
                        context,
                        chatMessage,
                        completedAssistantMessages,
                        cancellationToken);
                }

                return true;

            case ExecutorFailedEvent failedEvent:
                await FinalizeActiveStreamsAsync(context, completedAssistantMessages);
                throw failedEvent.Data ?? new InvalidOperationException(
                    $"Workflow executor '{failedEvent.ExecutorId}' failed without an exception payload.");

            case RequestInfoEvent requestInfoEvent:
                await FinalizeActiveStreamsAsync(context, completedAssistantMessages);
                throw new InvalidOperationException(
                    $"Workflow requested unsupported external input: {requestInfoEvent.Request}");

            default:
                return false;
        }
    }

    private static void ApplyProjectedEvent(StreamingAppChatMessage stream, HarnessResponseEvent responseEvent)
    {
        switch (responseEvent)
        {
            case HarnessTextDelta text:
                stream.Append(text.Text);
                break;
            case HarnessReasoningDelta reasoning:
                stream.AppendReasoning(reasoning.Text);
                break;
            case HarnessToolCallStarted started:
                stream.StartToolInvocation(ToViewState(started));
                break;
            case HarnessToolCallCompleted completed:
                stream.UpdateToolInvocation(ToViewState(completed));
                break;
            case HarnessToolCallFailed failed:
                stream.UpdateToolInvocation(ToViewState(failed));
                break;
        }
    }

    private static ToolInvocationViewState ToViewState(HarnessToolCallStarted value) => new(
        value.CallId, value.RegisteredName, value.OriginalName, value.Source, value.ServerName,
        value.BindingName, value.IsInteractive, value.Arguments, null, null,
        ToolInvocationStatus.Running, value.StartedAt, null);

    private static ToolInvocationViewState ToViewState(HarnessToolCallCompleted value) => new(
        value.CallId, value.RegisteredName, value.OriginalName, value.Source, value.ServerName,
        value.BindingName, value.IsInteractive, value.Arguments, value.Result, null,
        ToolInvocationStatus.Succeeded, value.StartedAt, value.CompletedAt);

    private static ToolInvocationViewState ToViewState(HarnessToolCallFailed value) => new(
        value.CallId, value.RegisteredName, value.OriginalName, value.Source, value.ServerName,
        value.BindingName, value.IsInteractive, value.Arguments, null, value.Error,
        ToolInvocationStatus.Failed, value.StartedAt, value.CompletedAt);

    private async Task PublishCompletedOutputMessageAsync(
        OrchestrationWorkflowEventStreamContext context,
        ChatMessage chatMessage,
        List<OrchestrationCompletedAssistantMessage> completedAssistantMessages,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var outputText = chatMessage.Text;
        if (string.IsNullOrWhiteSpace(outputText))
        {
            return;
        }

        var speakerId = ResolveOutputSpeakerId(context, chatMessage);
        var speakerName = ResolveSpeakerName(context, speakerId) ?? chatMessage.AuthorName;
        var existing = context.ActiveStreams.Values.LastOrDefault();

        if (existing is not null)
        {
            var existingSpeakerId = existing.AgentId;
            if (IsSameSpeaker(existingSpeakerId, existing.AgentName, speakerId, speakerName))
            {
                UpdateStreamSpeaker(existing, speakerId, speakerName);

                if (!string.Equals(existing.AnswerContent, outputText, StringComparison.Ordinal))
                {
                    existing.ReplaceAnswer(outputText);
                }

                await FinalizeStreamAsync(context, existing, completedAssistantMessages);
                return;
            }

            await FinalizeStreamAsync(context, existing, completedAssistantMessages);
        }

        var finalMessage = new AppChatMessage(
            outputText,
            DateTime.Now,
            AppChatRole.Assistant,
            agentId: speakerId,
            agentName: speakerName);
        await context.AddMessageAsync(finalMessage);
        completedAssistantMessages.Add(new OrchestrationCompletedAssistantMessage(
            finalMessage,
            speakerId));
    }

    private static IEnumerable<ChatMessage> GetUndeliveredOutputMessages(
        OrchestrationWorkflowEventStreamContext context,
        IReadOnlyList<ChatMessage> outputMessages,
        IReadOnlyList<OrchestrationDeliveredAssistantMessage> deliveredAssistantMessages,
        IReadOnlyList<OrchestrationCompletedAssistantMessage> completedAssistantMessages)
    {
        var deliveredMessages = deliveredAssistantMessages
            .Concat(completedAssistantMessages.Select(static completedMessage =>
                new OrchestrationDeliveredAssistantMessage(
                    completedMessage.Message.Content ?? string.Empty,
                    completedMessage.SpeakerId ?? completedMessage.Message.AgentId,
                    completedMessage.Message.AgentName)))
            .Concat(context.ActiveStreams.Select(stream =>
                new OrchestrationDeliveredAssistantMessage(
                    stream.Value.Content ?? string.Empty,
                    stream.Value.AgentId,
                    stream.Value.AgentName)))
            .ToList();
        var skipCount = FindDeliveredOutputOverlap(context, outputMessages, deliveredMessages);

        for (var index = skipCount; index < outputMessages.Count; index++)
        {
            yield return outputMessages[index];
        }
    }

    private static int FindDeliveredOutputOverlap(
        OrchestrationWorkflowEventStreamContext context,
        IReadOnlyList<ChatMessage> outputMessages,
        IReadOnlyList<OrchestrationDeliveredAssistantMessage> deliveredMessages)
    {
        var maxOverlap = Math.Min(outputMessages.Count, deliveredMessages.Count);
        for (var overlap = maxOverlap; overlap > 0; overlap--)
        {
            var deliveredStartIndex = deliveredMessages.Count - overlap;
            var matches = true;

            for (var index = 0; index < overlap; index++)
            {
                if (!IsSameDeliveredAssistantMessage(
                        context,
                        outputMessages[index],
                        deliveredMessages[deliveredStartIndex + index]))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return overlap;
            }
        }

        return 0;
    }

    private static bool IsSameDeliveredAssistantMessage(
        OrchestrationWorkflowEventStreamContext context,
        ChatMessage outputMessage,
        OrchestrationDeliveredAssistantMessage deliveredMessage)
    {
        if (!string.Equals(
                outputMessage.Text?.Trim(),
                deliveredMessage.Content.Trim(),
                StringComparison.Ordinal))
        {
            return false;
        }

        var outputSpeakerId = ResolveOutputSpeakerId(context, outputMessage);
        var outputSpeakerName = ResolveSpeakerName(context, outputSpeakerId) ?? outputMessage.AuthorName;

        return string.IsNullOrWhiteSpace(outputSpeakerId) ||
               string.IsNullOrWhiteSpace(deliveredMessage.SpeakerId) ||
               IsSameSpeaker(
            deliveredMessage.SpeakerId,
            deliveredMessage.SpeakerName,
            outputSpeakerId,
            outputSpeakerName);
    }

    private async Task<StreamingAppChatMessage> GetOrCreateStreamAsync(
        OrchestrationWorkflowEventStreamContext context,
        string? executorId,
        string outputText,
        List<OrchestrationCompletedAssistantMessage> completedAssistantMessages,
        CancellationToken cancellationToken)
    {
        var speakerId = ResolveExecutorSpeakerId(context, executorId);
        var speakerName = ResolveSpeakerName(context, speakerId);
        var existing = context.ActiveStreams.Values.LastOrDefault();
        if (existing is not null)
        {
            var existingSpeakerId = existing.AgentId;
            if (ShouldContinueCurrentStream(
                    existing,
                    existingSpeakerId,
                    speakerId,
                    speakerName,
                    outputText))
            {
                UpdateStreamSpeaker(existing, speakerId, speakerName);

                return existing;
            }

            await FinalizeStreamAsync(context, existing, completedAssistantMessages);
        }

        var stream = streamingBridge.Create(speakerId, speakerName);
        context.ActiveStreams[stream.Id] = stream;
        await context.AddMessageAsync(stream);
        cancellationToken.ThrowIfCancellationRequested();
        return stream;
    }

    private async Task FinalizeStreamAsync(
        OrchestrationWorkflowEventStreamContext context,
        StreamingAppChatMessage stream,
        List<OrchestrationCompletedAssistantMessage> completedAssistantMessages)
    {
        var finalMessage = streamingBridge.Complete(stream);

        context.ReplaceMessage(stream, finalMessage);
        context.ActiveStreams.Remove(stream.Id);
        if (!string.IsNullOrWhiteSpace(finalMessage.Content))
        {
            completedAssistantMessages.Add(new OrchestrationCompletedAssistantMessage(
                finalMessage,
                finalMessage.AgentId));
        }

        await context.NotifyMessageUpdatedAsync(finalMessage, true);
    }

    private static IEnumerable<ChatMessage> ExtractOutputMessages(WorkflowOutputEvent outputEvent)
    {
        if (outputEvent is AgentResponseEvent responseEvent)
        {
            var executorId = GetNativeExecutorId(responseEvent.Response.AdditionalProperties) ?? responseEvent.ExecutorId;
            return responseEvent.Response.Messages.Select(message =>
            {
                var copy = message.Clone();
                copy.AdditionalProperties ??= [];
                copy.AdditionalProperties[WorkflowAgentAdditionalProperties.ExecutorId] = executorId;
                return copy;
            });
        }

        if (outputEvent.Is<List<ChatMessage>>(out var listMessages) && listMessages is not null)
        {
            return listMessages;
        }

        if (outputEvent.Is<IReadOnlyList<ChatMessage>>(out var readOnlyMessages) && readOnlyMessages is not null)
        {
            return readOnlyMessages;
        }

        if (outputEvent.Is<ChatMessage>(out var singleMessage) && singleMessage is not null)
        {
            return [singleMessage];
        }

        if (outputEvent.Is<string>(out var stringMessage) && !string.IsNullOrWhiteSpace(stringMessage))
        {
            return [new ChatMessage(ChatRole.Assistant, stringMessage)];
        }

        return [];
    }

    private static string? ResolveSpeakerName(
        OrchestrationWorkflowEventStreamContext context,
        string? speakerId)
    {
        if (string.IsNullOrWhiteSpace(speakerId))
        {
            return null;
        }

        return context.AgentNamesById.TryGetValue(speakerId, out var speakerName)
            ? speakerName
            : speakerId;
    }

    private static string? ResolveExecutorSpeakerId(OrchestrationWorkflowEventStreamContext context, string? executorId) =>
        !string.IsNullOrWhiteSpace(executorId) && context.AgentIdsByExecutorId.TryGetValue(executorId, out var speakerId)
            ? speakerId : null;

    private static string? GetNativeExecutorId(AdditionalPropertiesDictionary? properties) =>
        properties?.TryGetValue(WorkflowAgentAdditionalProperties.ExecutorId, out var value) == true
            ? value as string : null;

    private static string? ResolveOutputSpeakerId(OrchestrationWorkflowEventStreamContext context, ChatMessage message)
    {
        var executorId = GetNativeExecutorId(message.AdditionalProperties);
        if (!string.IsNullOrWhiteSpace(executorId))
            return ResolveExecutorSpeakerId(context, executorId);

        // Aggregate workflow outputs may contain legacy messages without executor metadata.
        // A display name is usable only if it uniquely identifies a participant.
        if (string.IsNullOrWhiteSpace(message.AuthorName))
            return null;
        var matches = context.AgentNamesById
            .Where(item => string.Equals(item.Value, message.AuthorName, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Key).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static void UpdateStreamSpeaker(
        StreamingAppChatMessage stream,
        string? speakerId,
        string? speakerName)
    {
        if (!string.IsNullOrWhiteSpace(speakerId) &&
            !string.Equals(stream.AgentId, speakerId, StringComparison.Ordinal))
        {
            stream.SetAgentId(speakerId);
        }

        if (!string.IsNullOrWhiteSpace(speakerName) &&
            !string.Equals(stream.AgentName, speakerName, StringComparison.Ordinal))
        {
            stream.SetAgentName(speakerName);
        }
    }

    private static bool ShouldContinueCurrentStream(
        StreamingAppChatMessage existing,
        string? existingSpeakerId,
        string? nextSpeakerId,
        string? nextSpeakerName,
        string outputText)
    {
        if (!string.IsNullOrWhiteSpace(nextSpeakerId) ||
            !string.IsNullOrWhiteSpace(nextSpeakerName))
        {
            return IsSameSpeaker(
                existingSpeakerId,
                existing.AgentName,
                nextSpeakerId,
                nextSpeakerName);
        }

        return WorkflowStreamingTextDelta.IsDuplicateOfCurrentMessage(existing.AnswerContent, outputText);
    }

    private static bool IsSameSpeaker(
        string? existingSpeakerId,
        string? existingSpeakerName,
        string? nextSpeakerId,
        string? nextSpeakerName)
    {
        if (!string.IsNullOrWhiteSpace(existingSpeakerId) &&
            !string.IsNullOrWhiteSpace(nextSpeakerId))
        {
            return string.Equals(existingSpeakerId, nextSpeakerId, StringComparison.OrdinalIgnoreCase);
        }

        if ((!string.IsNullOrWhiteSpace(existingSpeakerId) ||
             !string.IsNullOrWhiteSpace(nextSpeakerId)) &&
            !string.IsNullOrWhiteSpace(existingSpeakerName) &&
            !string.IsNullOrWhiteSpace(nextSpeakerName))
        {
            return string.Equals(existingSpeakerName, nextSpeakerName, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(existingSpeakerName, nextSpeakerName, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class OrchestrationWorkflowEventStreamContext
{
    public required string ModelName { get; init; }

    public required IReadOnlyList<IAppChatMessage> Messages { get; init; }

    public required IDictionary<Guid, StreamingAppChatMessage> ActiveStreams { get; init; }

    public required IReadOnlyDictionary<string, string> AgentIdsByExecutorId { get; init; }

    public required IReadOnlyDictionary<string, string> AgentNamesById { get; init; }

    public required Func<IAppChatMessage, Task> AddMessageAsync { get; init; }

    public required Action<IAppChatMessage, IAppChatMessage> ReplaceMessage { get; init; }

    public required Func<IAppChatMessage, bool, Task> NotifyMessageUpdatedAsync { get; init; }
}

internal sealed record OrchestrationDeliveredAssistantMessage(
    string Content,
    string? SpeakerId,
    string? SpeakerName);
