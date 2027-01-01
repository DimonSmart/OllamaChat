using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;

namespace ChatClient.Application.Services.Agentic;

public sealed class ChatEngineSessionStartRequest
{
    public required AppChatConfiguration Configuration { get; init; }

    public required IReadOnlyList<ResolvedChatAgent> Agents { get; init; }

    public ChatRuntimeParticipantDescriptor? RuntimeParticipant { get; init; }

    public AgentDefinitionReference? RuntimeReference { get; init; }

    public ServerModel? RuntimeDefaultModel { get; init; }

    public AgentLaunchBehavior LaunchBehavior { get; init; } = AgentLaunchBehavior.WaitForUserMessage;

    public IReadOnlyDictionary<string, string> RuntimeInputs { get; init; } =
        new Dictionary<string, string>();

    public AgentSessionOverrides Overrides { get; init; } = new();

    public ChatEngineSessionStartRequest Snapshot() => Snapshot(Overrides);

    public ChatEngineSessionStartRequest Snapshot(AgentSessionOverrides overrides) =>
        new()
        {
            Configuration = Configuration,
            Agents = Agents.ToList(),
            RuntimeParticipant = RuntimeParticipant,
            RuntimeReference = RuntimeReference,
            RuntimeDefaultModel = RuntimeDefaultModel,
            LaunchBehavior = LaunchBehavior,
            RuntimeInputs = new Dictionary<string, string>(
                RuntimeInputs,
                StringComparer.OrdinalIgnoreCase),
            Overrides = overrides.Snapshot()
        };
}
