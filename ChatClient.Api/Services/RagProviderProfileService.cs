using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public sealed class RagProviderProfileService(
    IRagProviderProfileRepository repository,
    IAgentTemplateRepository agentTemplateRepository) : ProfileService<RagProviderProfile>(repository, "RAG Provider"), IRagProviderProfileService
{
    protected override async Task BeforeDeleteAsync(RagProviderProfile profile)
    {
        var users = (await agentTemplateRepository.GetAllAsync()).Where(x => x.RagProviderProfileId == profile.Id).Select(x => x.AgentName).ToList();
        if (users.Count != 0)
            throw new InvalidOperationException($"RAG Provider profile '{profile.Name}' is used by saved agents: {string.Join(", ", users)}.");
    }

    protected override void NormalizeAndValidateFields(RagProviderProfile profile)
    {
        profile.FunctionToolDescription = NormalizeOptionalText(profile.FunctionToolDescription);
        profile.AdditionalContextInstructions = NormalizeOptionalText(profile.AdditionalContextInstructions);
        profile.CitationsPrompt = NormalizeOptionalText(profile.CitationsPrompt);
        RagProviderProfileValidator.Validate(profile);
    }
}
