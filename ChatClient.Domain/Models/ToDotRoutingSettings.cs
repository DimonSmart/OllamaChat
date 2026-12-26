using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

/// <summary>User-approved saved agents and launch resources for persistent ToDot topics.</summary>
public sealed class ToDotRoutingSettings
{
    [JsonPropertyName("agentTemplateIds")] public List<Guid> AgentTemplateIds { get; set; } = [];
    [JsonPropertyName("workspaceId")] public Guid? WorkspaceId { get; set; }
    [JsonPropertyName("sandboxProfileId")] public Guid? SandboxProfileId { get; set; }

    public bool Allows(Guid agentId) => agentId == ToDotAgentDefinitions.TopicId ||
        agentId != Guid.Empty && agentId != ToDotAgentDefinitions.ToDotId && AgentTemplateIds.Contains(agentId);
}
