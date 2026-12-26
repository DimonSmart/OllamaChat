namespace ChatClient.Domain.Models;

public sealed class AgentExecutionSpec : AgentModelBase
{
    public AgentExecutionSpec() { }

    public AgentExecutionSpec(AgentModelBase source) : base(source) { }

    public AgentExecutionSpec Clone() => new(this);
}
