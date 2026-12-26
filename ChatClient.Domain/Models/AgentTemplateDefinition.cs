using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

public sealed class AgentTemplateDefinition : AgentModelBase
{
    /// <summary>Optional default sandbox profile for launching this saved agent.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? DefaultSandboxProfileId { get; set; }

    public AgentTemplateDefinition() { }

    private AgentTemplateDefinition(AgentTemplateDefinition source) : base(source)
    {
        DefaultSandboxProfileId = source.DefaultSandboxProfileId;
    }

    public AgentTemplateDefinition Clone() => new(this);
}
