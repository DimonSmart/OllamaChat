using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services.AgentRuntime;

internal sealed class WorkflowExecutionContext
{
    public List<IAppChatMessage> Messages { get; } = [];

    public List<string> AssistantSpeakerIds { get; } = [];

    public Dictionary<Guid, StreamingAppChatMessage> ActiveStreams { get; } = [];

    public Dictionary<Guid, int> StreamContentLengths { get; } = [];

    public HashSet<Guid> EmittedCompletedMessageIds { get; } = [];

    // Framework event sources are translated immediately to the participant's stable ID.
    public Dictionary<string, string> ParticipantIdsByExecutorId { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> ParticipantNamesById { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public void RegisterParticipant(string participantId, string displayName, string executorId)
    {
        if (!ParticipantIdsByExecutorId.TryAdd(executorId, participantId))
            throw new InvalidOperationException($"Duplicate workflow executor ID: '{executorId}'.");

        ParticipantNamesById[participantId] = displayName;
    }
}
