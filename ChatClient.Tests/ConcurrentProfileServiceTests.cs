using ChatClient.Api.Services;
using ChatClient.Api.Services.Sandbox;
using ChatClient.Api.Services.Seed;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatClient.Tests;

public sealed class ConcurrentProfileServiceTests
{
    [Theory]
    [InlineData("todo")]
    [InlineData("mode")]
    [InlineData("skills")]
    [InlineData("file")]
    [InlineData("compaction")]
    [InlineData("sandbox")]
    [InlineData("rag")]
    public async Task ConcurrentCreatesUpdatesDeletesAndDuplicateNamesAreSerialized(string kind)
    {
        var root = Directory.CreateTempSubdirectory("profiles-");
        try
        {
            var path = Path.Combine(root.FullName, "profiles.json");
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["TodoProviderProfiles:FilePath"] = path,
                    ["AgentModeProviderProfiles:FilePath"] = path,
                    ["AgentSkillsProfiles:FilePath"] = path,
                    ["FileAccessProviderProfiles:FilePath"] = path,
                    ["CompactionProfiles:FilePath"] = path,
                    ["SandboxProfiles:FilePath"] = path,
                    ["RagProviderProfiles:FilePath"] = path,
                    ["AgentTemplates:FilePath"] = Path.Combine(root.FullName, "agents.json")
                }).Build();
            var agents = new AgentTemplateRepository(configuration, NullLogger<AgentTemplateRepository>.Instance);
            var docker = new DockerSandboxProvider(NullLogger<DockerSandboxProvider>.Instance);
            switch (kind)
            {
                case "todo":
                    await Verify(() => new TodoProviderProfileService(new TodoProviderProfileRepository(configuration, NullLogger<TodoProviderProfileRepository>.Instance)),
                        () => new TodoProviderProfile());
                    break;
                case "mode":
                    await Verify(() => new AgentModeProviderProfileService(new AgentModeProviderProfileRepository(configuration, NullLogger<AgentModeProviderProfileRepository>.Instance)),
                        () => new AgentModeProviderProfile { DefaultMode = "plan", Modes = [new() { Name = "plan", Instructions = "Plan." }] });
                    break;
                case "skills":
                    await Verify(() => new AgentSkillsProfileService(new AgentSkillsProfileRepository(configuration, NullLogger<AgentSkillsProfileRepository>.Instance)),
                        () => new AgentSkillsProfile());
                    break;
                case "file":
                    await Verify(() => new FileAccessProviderProfileService(new FileAccessProviderProfileRepository(configuration, NullLogger<FileAccessProviderProfileRepository>.Instance)),
                        () => new FileAccessProviderProfile());
                    break;
                case "compaction":
                    await Verify(() =>
                    {
                        var repository = new CompactionProfileRepository(configuration, NullLogger<CompactionProfileRepository>.Instance);
                        return new CompactionProfileService(repository, agents, new CompactionProfileSeeder(repository));
                    }, () => new CompactionProfile());
                    break;
                case "sandbox":
                    await Verify(() => new SandboxProfileService(new SandboxProfileRepository(configuration, NullLogger<SandboxProfileRepository>.Instance), new SandboxProviderRegistry([docker])),
                        () => new SandboxProfile { ProviderType = docker.Type, Configuration = docker.DefaultConfiguration });
                    break;
                case "rag":
                    await Verify(() => new RagProviderProfileService(new RagProviderProfileRepository(configuration, NullLogger<RagProviderProfileRepository>.Instance), agents),
                        () => new RagProviderProfile());
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task DockerProfileShellApprovalIsExplicitAndPersisted()
    {
        var root = Directory.CreateTempSubdirectory("shell-approval-");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["SandboxProfiles:FilePath"] = Path.Combine(root.FullName, "profiles.json") }).Build();
            var docker = new DockerSandboxProvider(NullLogger<DockerSandboxProvider>.Instance);
            var registry = new SandboxProviderRegistry([docker]);
            Assert.True(Assert.Single(registry.GetProviders()).SupportsAutoApproveShellCommands);
            SandboxProfileService Service() => new(new SandboxProfileRepository(configuration, NullLogger<SandboxProfileRepository>.Instance), registry);

            var profile = new SandboxProfile
            {
                Name = "Trusted coding",
                ProviderType = docker.Type,
                Configuration = docker.DefaultConfiguration
            };
            await Service().CreateAsync(profile);
            Assert.False(profile.AutoApproveShellCommands);
            profile.AutoApproveShellCommands = true;
            await Service().UpdateAsync(profile);
            Assert.True((await Service().GetByIdAsync(profile.Id))!.AutoApproveShellCommands);
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task Verify<T>(Func<IProfileService<T>> newService, Func<T> newProfile)
        where T : class, IProfile
    {
        const int count = 24;
        var sharedId = Guid.NewGuid();
        T Profile(string name)
        {
            var profile = newProfile();
            profile.Id = name.StartsWith("Profile ", StringComparison.Ordinal) ? sharedId : Guid.NewGuid();
            profile.Name = name;
            return profile;
        }

        // Separate repository instances still coordinate by canonical file path.
        await Task.WhenAll(Enumerable.Range(0, count).Select(i => newService().CreateAsync(Profile($"Profile {i}"))));
        var stored = (await newService().GetAllAsync()).OrderBy(x => x.Name).ToArray();
        Assert.Equal(count, stored.Length);
        Assert.Equal(count, stored.Select(x => x.Id).Distinct().Count());

        var modified = stored.Take(count / 2).ToArray();
        var deleted = stored.Skip(count / 2).ToArray();
        var createdAt = modified.ToDictionary(x => x.Id, x => x.CreatedAt);
        foreach (var profile in modified)
            profile.Name += " updated";
        await Task.WhenAll(
            modified.Select(profile => newService().UpdateAsync(profile))
                .Concat(deleted.Select(profile => newService().DeleteAsync(profile.Id)))
                .Concat(Enumerable.Range(0, count).Select(i => newService().CreateAsync(Profile($"New {i}")))));
        var final = await newService().GetAllAsync();
        Assert.Equal(count + count / 2, final.Count);
        foreach (var profile in modified)
        {
            var persisted = Assert.Single(final, x => x.Id == profile.Id);
            Assert.Equal(profile.Name, persisted.Name);
            Assert.Equal(createdAt[profile.Id], persisted.CreatedAt);
        }
        Assert.DoesNotContain(final, x => deleted.Any(d => d.Id == x.Id));

        var duplicateAttempts = await Task.WhenAll(Enumerable.Range(0, count).Select(async i =>
        {
            try
            {
                await newService().CreateAsync(Profile(i % 2 == 0 ? " Same " : "same"));
                return true;
            }
            catch (ArgumentException) { return false; }
        }));
        Assert.Single(duplicateAttempts, succeeded => succeeded);
        Assert.Equal(final.Count + 1, (await newService().GetAllAsync()).Count);
    }
}
