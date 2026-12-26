using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public sealed class SandboxProfileService(
    ISandboxProfileRepository repository,
    ISandboxProviderRegistry sandboxProviderRegistry) : ProfileService<SandboxProfile>(repository, "Sandbox"), ISandboxProfileService
{
    protected override void NormalizeAndValidateFields(SandboxProfile profile)
    {
        profile.ProviderType = profile.ProviderType?.Trim() ?? string.Empty;
        profile.Configuration = profile.Configuration?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(profile.ProviderType))
        {
            throw new ArgumentException("Provider type is required.", nameof(profile));
        }

        if (string.IsNullOrWhiteSpace(profile.Configuration))
        {
            throw new ArgumentException("Sandbox configuration is required.", nameof(profile));
        }

        var provider = sandboxProviderRegistry.GetRequired(profile.ProviderType);
        if (profile.AutoApproveShellCommands && !provider.SupportsAutoApproveShellCommands)
            throw new ArgumentException("This sandbox provider does not support automatic shell approval.", nameof(profile));

        var definition = provider.ParseDefinition(profile.Configuration);
        var validation = provider.ValidateDefinition(definition);
        if (!validation.IsValid)
        {
            throw new ArgumentException(string.Join(Environment.NewLine, validation.Errors), nameof(profile));
        }
    }
}
