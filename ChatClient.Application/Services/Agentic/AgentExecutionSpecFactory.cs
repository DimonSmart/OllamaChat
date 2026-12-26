using ChatClient.Domain.Models;

namespace ChatClient.Application.Services.Agentic;

public static class AgentExecutionSpecFactory
{
    public static AgentExecutionSpec FromTemplate(AgentTemplateDefinition source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var spec = new AgentExecutionSpec(source);
        spec.BackgroundAgentIds = spec.BackgroundAgentIds.Distinct().ToList();
        spec.KnowledgeStoreIds = spec.KnowledgeStoreIds.Distinct().ToList();
        return spec;
    }

    public static AgentExecutionSpec FromTemplate(AgentTemplateDefinition source, ServerModel model)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(model);

        var spec = FromTemplate(source);
        spec.LlmId = model.ServerId;
        spec.ModelName = model.ModelName;
        return spec;
    }

    public static AgentExecutionSpec WithResolvedModel(AgentExecutionSpec source, ServerModel model)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(model);

        var spec = source.Clone();
        spec.LlmId = model.ServerId;
        spec.ModelName = model.ModelName;
        return spec;
    }
}
