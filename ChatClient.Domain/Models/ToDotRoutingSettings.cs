using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

/// <summary>User-approved saved agents and launch resources for persistent ToDot topics.</summary>
public sealed class ToDotRoutingSettings
{
    [JsonPropertyName("agentTemplateIds")] public List<Guid> AgentTemplateIds { get; set; } = [];
    [JsonPropertyName("sharedSandboxProfileId")] public Guid? SharedSandboxProfileId { get; set; }

    [JsonPropertyName("sharedSandboxAutoApprove")] public bool SharedSandboxAutoApprove { get; set; }

    public bool Allows(Guid agentId) => agentId == ToDotAgentDefinitions.TopicId ||
        agentId != Guid.Empty && agentId != ToDotAgentDefinitions.ToDotId && AgentTemplateIds.Contains(agentId);
}


/// <summary>One saved ToDot owns its launch environment and explicitly selected specialists.
/// Application settings are defaults for new ToDots, not runtime overrides of existing ones.</summary>
public sealed record ToDotExecutionSettings(
    string WorkspacesRoot,
    Guid? SharedSandboxProfileId,
    Guid[] AgentTemplateIds)
{
    public static ToDotExecutionSettings FromDefaults(UserSettings settings) =>
        new(settings.WorkspacesRoot, settings.ToDotRouting.SharedSandboxProfileId,
            settings.ToDotRouting.AgentTemplateIds.Distinct().Order().ToArray());

    public bool Allows(Guid agentId) => agentId == ToDotAgentDefinitions.TopicId ||
        agentId != Guid.Empty && agentId != ToDotAgentDefinitions.ToDotId && AgentTemplateIds.Contains(agentId);

    public ToDotExecutionSettings Snapshot() =>
        this with { AgentTemplateIds = AgentTemplateIds.Distinct().Order().ToArray() };

    public static bool Equivalent(ToDotExecutionSettings? left, ToDotExecutionSettings? right) =>
        left is null ? right is null : right is not null &&
        string.Equals(left.WorkspacesRoot, right.WorkspacesRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
        left.SharedSandboxProfileId == right.SharedSandboxProfileId &&
        left.AgentTemplateIds.ToHashSet().SetEquals(right.AgentTemplateIds);
}
