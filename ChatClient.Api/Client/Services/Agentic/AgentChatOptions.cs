using ChatClient.Domain.Models;
using Microsoft.Extensions.AI;

namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>Provider-specific sampling options shared by Harness defaults and every invocation.</summary>
internal static class AgentChatOptions
{
    internal static ChatOptions Create(ServerModel model, AgentModelBase? agent, ServerType? serverType)
    {
        ArgumentNullException.ThrowIfNull(model);
        var options = new ChatOptions
        {
            ModelId = model.ModelName,
            Temperature = ResolveTemperature(model, agent?.Temperature)
        };

        if (serverType == ServerType.Ollama && agent?.RepeatPenalty is double repeatPenalty)
        {
            options.AdditionalProperties = new()
            {
                ["repeat_penalty"] = repeatPenalty
            };
        }

        return options;
    }

    internal static float? ResolveTemperature(ServerModel model, double? configuredTemperature)
    {
        ArgumentNullException.ThrowIfNull(model);
        return configuredTemperature is double temperature &&
               !model.ModelName.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase)
            ? (float)temperature
            : null;
    }
}
