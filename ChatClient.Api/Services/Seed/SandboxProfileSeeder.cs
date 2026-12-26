using ChatClient.Api.Services.Sandbox;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services.Seed;

public sealed class SandboxProfileSeeder(
    ISandboxProfileRepository repository,
    ISandboxProviderRegistry sandboxProviderRegistry)
{
    private static readonly Guid DefaultDockerProfileId = Guid.Parse("6808d695-74fd-4bbf-a752-d4b1d74e7fd4");
    private const string DefaultDockerProfileName = ".NET 10 Small";
    private const string LegacyDefaultDockerConfiguration =
        """
        image: mcr.microsoft.com/dotnet/sdk:10.0-noble
        network: none
        cpuLimit: 1
        memoryMb: 1024
        pidsLimit: 256
        commandTimeoutSeconds: 600
        maxOutputKb: 64
        user: "65534:65534"
        readOnlyRoot: true
        """;

    public Task SeedAsync() => repository.MutateAsync(profiles =>
    {
        var provider = sandboxProviderRegistry.GetRequired(DockerSandboxProvider.ProviderType);
        var existingProfile = profiles.FirstOrDefault(profile =>
            profile.Id == DefaultDockerProfileId ||
            string.Equals(profile.Name, DefaultDockerProfileName, StringComparison.OrdinalIgnoreCase));

        if (existingProfile is not null)
        {
            if (IsLegacyDefaultProfile(existingProfile, provider))
            {
                existingProfile.Configuration = provider.DefaultConfiguration;
                existingProfile.UpdatedAt = DateTime.UtcNow;
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        var now = DateTime.UtcNow;
        profiles.Add(new SandboxProfile
        {
            Id = DefaultDockerProfileId,
            Name = DefaultDockerProfileName,
            ProviderType = provider.Type,
            Configuration = provider.DefaultConfiguration,
            CreatedAt = now,
            UpdatedAt = now
        });

        return Task.FromResult(true);
    });

    private static bool IsLegacyDefaultProfile(SandboxProfile profile, ISandboxProvider provider)
    {
        if (!string.Equals(profile.ProviderType, provider.Type, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(profile.Configuration))
        {
            return false;
        }

        return string.Equals(
            NormalizeConfiguration(profile.Configuration),
            NormalizeConfiguration(LegacyDefaultDockerConfiguration),
            StringComparison.Ordinal);
    }

    private static string NormalizeConfiguration(string configuration) =>
        configuration.ReplaceLineEndings("\n").Trim();
}
