namespace ChatClient.Domain.Models;

public sealed class AgentTemplateDefinition : AgentModelBase
{
    public AgentTemplateDefinition() { }

    private AgentTemplateDefinition(AgentTemplateDefinition source) : base(source) { }

    public AgentTemplateDefinition Clone() => new(this);
}
