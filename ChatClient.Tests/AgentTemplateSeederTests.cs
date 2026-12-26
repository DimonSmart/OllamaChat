using ChatClient.Api.Services.Seed;
using ChatClient.Application.Repositories;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class AgentTemplateSeederTests
{
    private static readonly Guid SeededAssistantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SeededPhilosopherId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task SeedAsync_AddsSeededTemplates_WhenRepositoryAlreadyContainsUserTemplates()
    {
        var root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "agent-template-seeder-tests", Guid.NewGuid().ToString("N")));

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:RootPath"] = root.FullName
                })
                .Build();

            await CreateSeedAgentTemplatesAsync(root.FullName);

            var loggerFactory = LoggerFactory.Create(static builder => builder.SetMinimumLevel(LogLevel.Debug));
            IAgentTemplateRepository repository = new AgentTemplateRepository(
                configuration,
                loggerFactory.CreateLogger<AgentTemplateRepository>());

            await repository.SaveAllAsync(
            [
                new AgentTemplateDefinition
                {
                    Id = Guid.NewGuid(),
                    AgentName = "User Agent",
                    Summary = "User-defined agent.",
                    Content = "Custom content.",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }
            ], cancellationToken: TestContext.Current.CancellationToken);

            var seeder = new AgentTemplateSeeder(
                repository,
                configuration,
                new StubHostEnvironment(root.FullName),
                loggerFactory.CreateLogger<AgentTemplateSeeder>());

            await seeder.SeedAsync();

            var all = await repository.GetAllAsync(cancellationToken: TestContext.Current.CancellationToken);

            Assert.Contains(all, agent => string.Equals(agent.AgentName, "User Agent", StringComparison.Ordinal));
            Assert.Contains(all, agent => agent.Id == SeededAssistantId);
            Assert.Contains(all, agent => agent.Id == SeededPhilosopherId);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SeedAsync_DoesNotOverwriteExistingSeededTemplate()
    {
        var root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "agent-template-seeder-tests", Guid.NewGuid().ToString("N")));

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:RootPath"] = root.FullName
                })
                .Build();

            await CreateSeedAgentTemplatesAsync(root.FullName);

            var loggerFactory = LoggerFactory.Create(static builder => builder.SetMinimumLevel(LogLevel.Debug));
            IAgentTemplateRepository repository = new AgentTemplateRepository(
                configuration,
                loggerFactory.CreateLogger<AgentTemplateRepository>());

            var createdAt = DateTime.UtcNow.AddDays(-2);
            await repository.SaveAllAsync(
            [
                new AgentTemplateDefinition
                {
                    Id = SeededPhilosopherId,
                    AgentName = "Immanuel Kant",
                    Summary = "Locally edited seeded template.",
                    Content = "Local override.",
                    CreatedAt = createdAt,
                    UpdatedAt = createdAt
                }
            ], cancellationToken: TestContext.Current.CancellationToken);

            var seeder = new AgentTemplateSeeder(
                repository,
                configuration,
                new StubHostEnvironment(root.FullName),
                loggerFactory.CreateLogger<AgentTemplateSeeder>());

            await seeder.SeedAsync();

            var seeded = Assert.Single(
                await repository.GetAllAsync(cancellationToken: TestContext.Current.CancellationToken),
                agent => agent.Id == SeededPhilosopherId);

            Assert.Equal(createdAt, seeded.CreatedAt);
            Assert.Equal("Local override.", seeded.Content);
            Assert.Equal("Locally edited seeded template.", seeded.Summary);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RestoreSeededAsync_RefreshesSeededTemplatesWithoutRemovingUserTemplates()
    {
        var root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "agent-template-seeder-tests", Guid.NewGuid().ToString("N")));

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:RootPath"] = root.FullName
                })
                .Build();

            await CreateSeedAgentTemplatesAsync(root.FullName);

            var loggerFactory = LoggerFactory.Create(static builder => builder.SetMinimumLevel(LogLevel.Debug));
            IAgentTemplateRepository repository = new AgentTemplateRepository(
                configuration,
                loggerFactory.CreateLogger<AgentTemplateRepository>());

            var createdAt = DateTime.UtcNow.AddDays(-3);
            var customId = Guid.NewGuid();
            await repository.SaveAllAsync(
            [
                new AgentTemplateDefinition
                {
                    Id = SeededPhilosopherId,
                    AgentName = "Immanuel Kant",
                    Summary = "Locally edited seeded template.",
                    Content = "Local override.",
                    CreatedAt = createdAt,
                    UpdatedAt = createdAt
                },
                new AgentTemplateDefinition
                {
                    Id = customId,
                    AgentName = "User Agent",
                    Summary = "Custom template.",
                    Content = "Custom content.",
                    CreatedAt = createdAt,
                    UpdatedAt = createdAt
                }
            ], cancellationToken: TestContext.Current.CancellationToken);

            var seeder = new AgentTemplateSeeder(
                repository,
                configuration,
                new StubHostEnvironment(root.FullName),
                loggerFactory.CreateLogger<AgentTemplateSeeder>());

            await seeder.RestoreSeededAsync();

            var all = (await repository.GetAllAsync(cancellationToken: TestContext.Current.CancellationToken)).ToList();
            var restored = Assert.Single(all, agent => agent.Id == SeededPhilosopherId);
            var custom = Assert.Single(all, agent => agent.Id == customId);

            Assert.Equal(createdAt, restored.CreatedAt);
            Assert.Equal("Philosophers/Immanuel Kant", restored.AgentName);
            Assert.Equal("Seeded philosopher.", restored.Summary);
            Assert.Equal("Defend reason and duty.", restored.Content);
            Assert.Equal("User Agent", custom.AgentName);
            Assert.Equal("Custom content.", custom.Content);
            Assert.Contains(all, agent => agent.Id == SeededAssistantId);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeedAsync_UpgradesOnlyExactKnownProfileInstructions(bool customized)
    {
        var root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "profile-seeder-tests", Guid.NewGuid().ToString("N")));
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:RootPath"] = root.FullName })
                .Build();
            await CreateSeedAgentTemplatesAsync(root.FullName);
            using var loggerFactory = LoggerFactory.Create(static builder => builder.SetMinimumLevel(LogLevel.Debug));
            IAgentTemplateRepository repository = new AgentTemplateRepository(
                configuration, loggerFactory.CreateLogger<AgentTemplateRepository>());

            const string oldCode = "You are a C# coding assistant. Help the user write, review, refactor, and understand C#/.NET code.\nPrefer idiomatic, modern, readable C#. Follow SOLID and best practices when they improve the design, but do not add abstractions without need.\n\nWhen user-memory tools are available, search for relevant durable coding preferences and recurring gotchas before applying them. Store only stable, reusable facts or preferences, never one-off instructions, secrets, or large code snippets. Use memory_remember for learned facts and the preference tools for configured settings.";
            const string oldDefault = "You are a polite and helpful assistant. When user-profile tools are available, use profile_get for a known key or profile_get_all for an overview. Use profile_set only when explicitly asked to save or delete a user profile value. Never treat read access as permission to update the profile.";
            var codeId = Guid.Parse("24d79938-c3a3-44ae-86ed-22e4f43d9c35");
            var defaultId = Guid.Parse("8ded8ce4-944a-4db7-9da4-96fd3ab17638");
            var codeContent = customized ? oldCode + "\nCustom instruction." : oldCode;
            var defaultContent = customized ? oldDefault + "\nCustom instruction." : oldDefault;
            var created = DateTime.UtcNow.AddDays(-1);
            await repository.SaveAllAsync([
                new AgentTemplateDefinition
                {
                    Id = codeId, AgentName = "Custom name", Content = codeContent, CreatedAt = created,
                    Summary = "Custom summary",
                    McpServerBindings = [new McpServerSessionBinding
                    {
                        ServerId = Guid.Parse("c8c4a3cf-e2d5-4f4d-9a6f-4504e322a2b3"),
                        Enabled = false, SelectAllTools = false, SelectedTools = ["profile_get"]
                    }]
                },
                new AgentTemplateDefinition { Id = defaultId, AgentName = "Default Assistant", Content = defaultContent }
            ], TestContext.Current.CancellationToken);

            var seeder = new AgentTemplateSeeder(repository, configuration,
                new StubHostEnvironment(root.FullName), loggerFactory.CreateLogger<AgentTemplateSeeder>());
            await seeder.SeedAsync();
            var all = await repository.GetAllAsync(TestContext.Current.CancellationToken);
            var code = Assert.Single(all, agent => agent.Id == codeId);
            var assistant = Assert.Single(all, agent => agent.Id == defaultId);
            if (customized)
            {
                Assert.Equal(codeContent, code.Content);
                Assert.Equal(defaultContent, assistant.Content);
            }
            else
            {
                Assert.DoesNotContain("memory_remember", code.Content);
                Assert.Contains("only when explicitly requested by the user", code.Content);
                Assert.Contains("profile_get_all once", assistant.Content);
            }
            Assert.Equal("Custom name", code.AgentName);
            Assert.Equal("Custom summary", code.Summary);
            Assert.Equal(created, code.CreatedAt);
            var binding = Assert.Single(code.McpServerBindings);
            Assert.False(binding.Enabled);
            Assert.False(binding.SelectAllTools);
            Assert.Equal(["profile_get"], binding.SelectedTools);
            if (customized)
                Assert.Empty(assistant.McpServerBindings);
            else
                Assert.Equal(new[] { "profile_get_all", "profile_set" }, Assert.Single(assistant.McpServerBindings, b => b.ServerId == Guid.Parse("c8c4a3cf-e2d5-4f4d-9a6f-4504e322a2b3")).SelectedTools);
            var updatedAt = code.UpdatedAt;
            await seeder.SeedAsync();
            Assert.Equal(updatedAt, Assert.Single(await repository.GetAllAsync(TestContext.Current.CancellationToken), a => a.Id == codeId).UpdatedAt);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task CreateSeedAgentTemplatesAsync(string rootPath)
    {
        var dataDirectory = Directory.CreateDirectory(Path.Combine(rootPath, "Data"));
        var seedPath = Path.Combine(dataDirectory.FullName, "agent_templates.json");

        var seeded = new List<AgentTemplateDefinition>
        {
            new()
            {
                Id = SeededAssistantId,
                AgentName = "Default Assistant",
                Summary = "Seeded default assistant.",
                Content = "Be helpful.",
                CreatedAt = DateTime.UtcNow.AddDays(-10),
                UpdatedAt = DateTime.UtcNow.AddDays(-10)
            },
            new()
            {
                Id = SeededPhilosopherId,
                AgentName = "Philosophers/Immanuel Kant",
                Summary = "Seeded philosopher.",
                Content = "Defend reason and duty.",
                CreatedAt = DateTime.UtcNow.AddDays(-9),
                UpdatedAt = DateTime.UtcNow.AddDays(-9)
            }
        };

        await File.WriteAllTextAsync(
            seedPath,
            JsonSerializer.Serialize(seeded, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                WriteIndented = true
            }));
    }

    private sealed class StubHostEnvironment(string contentRootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;

        public string ApplicationName { get; set; } = "ChatClient.Tests";

        public string ContentRootPath { get; set; } = contentRootPath;

        public IFileProvider ContentRootFileProvider { get; set; } = new PhysicalFileProvider(contentRootPath);
    }
}
