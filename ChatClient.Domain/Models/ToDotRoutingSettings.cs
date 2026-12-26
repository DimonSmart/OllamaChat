using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

/// <summary>User-approved saved agents and launch resources for persistent ToDot topics.</summary>
public sealed class ToDotRoutingSettings
{
    [JsonPropertyName("agentTemplateIds")] public List<Guid> AgentTemplateIds { get; set; } = [];
    [JsonPropertyName("workspaceId")] public Guid? WorkspaceId { get; set; }
    [JsonPropertyName("sharedSandboxProfileId")] public Guid? SharedSandboxProfileId { get; set; }

    [JsonPropertyName("sharedSandboxAutoApprove")] public bool SharedSandboxAutoApprove { get; set; }

    public bool Allows(Guid agentId) => agentId == ToDotAgentDefinitions.TopicId ||
        agentId != Guid.Empty && agentId != ToDotAgentDefinitions.ToDotId && AgentTemplateIds.Contains(agentId);
}
