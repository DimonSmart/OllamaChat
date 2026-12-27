using ChatClient.Api.Services.BuiltIn;
using ChatClient.Api.Services.Seed;
using ChatClient.Application.Repositories;
using ChatClient.Domain.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class DemoAgentCatalogTests
{
    private static readonly Guid CodeId = Guid.Parse("24d79938-c3a3-44ae-86ed-22e4f43d9c35");
    private static readonly Guid KantId = Guid.Parse("ab38adc6-74a2-4ccc-924b-eb1bce9d0985");
    private static readonly Guid RustId = Guid.Parse("f8d5a9a7-1f6c-48bf-9802-bbd57f287c31");
    private static readonly Guid ChefId = Guid.Parse("1ba745dd-d354-4a93-9a42-153e4b6e729a");
    private static readonly Guid TranslatorId = Guid.Parse("598953dc-2e3c-41af-8623-809f58a62417");
    private static readonly Guid EvansId = Guid.Parse("1cc09e80-911d-47cc-af6d-c0b78c1a587f");
    private static readonly Guid ReadmeId = Guid.Parse("0ec2d881-8c37-4f45-9b53-1f564a82fca2");

    [Fact]
    public async Task FreshCatalogHasFourteenPurposefulAgentsAndNoDanglingBackgroundReferences()
    {
        var fixture = new Fixture();
        await fixture.Seeder.SeedAsync();
        Assert.Equal(14, fixture.Agents.Count);
        Assert.Equal(14, fixture.Agents.Select(a => a.Id).Distinct().Count());
        var assistant = Assert.Single(fixture.Agents, agent => agent.AgentName == "Default Assistant");
        AssertDefaultProfileBinding(assistant);
        Assert.DoesNotContain(fixture.Agents.Where(agent => agent.Id != assistant.Id && agent.Id != ToDotAgentDefinitions.ToDotId && agent.Id != ToDotAgentDefinitions.TopicId)
            .SelectMany(agent => agent.McpServerBindings), binding => binding.Matches(BuiltInUserProfileMcpServerTools.Descriptor) ||
                binding.Matches(BuiltInChatContextMcpServerTools.Descriptor) || binding.Matches(BuiltInScheduledTasksMcpServerTools.Descriptor));
        var code = Assert.Single(fixture.Agents, agent => agent.Id == CodeId);
        Assert.True(code.EnableShell);
        Assert.NotNull(code.FileAccessProviderProfileId);
        Assert.Contains("/workspace", code.Content);
        Assert.Empty(code.McpServerBindings);
        Assert.Equal(new[] { ReadmeId }, code.BackgroundAgentIds);
        var profile = Assert.Single(fixture.Profiles, item => item.Id == code.FileAccessProviderProfileId);
        Assert.Equal(FileAccessMode.ReadWrite, profile.AccessMode);
        Assert.True(profile.RequireWriteApproval);
        Assert.Equal(5, fixture.Agents.Count(a => a.AgentName.StartsWith("Philosophers/", StringComparison.Ordinal)));
        Assert.Contains(fixture.Agents, a => a.AgentName == "Philosophers/Socrates");
        Assert.Contains(fixture.Agents, a => a.AgentName == "Philosophers/Niccolò Machiavelli");
        Assert.Contains(fixture.Agents, a => a.Id == KantId);
        Assert.Equal(4, fixture.Agents.Count(a => a.AgentName.StartsWith("Demos/Factory/", StringComparison.Ordinal)));
        var ids = fixture.Agents.Select(a => a.Id).ToHashSet();
        Assert.All(fixture.Agents.SelectMany(a => a.BackgroundAgentIds), child => Assert.Contains(child, ids));
        await fixture.Seeder.SeedAsync();
        Assert.Equal(14, fixture.Agents.Count);
    }

    [Fact]
    public async Task ToDotRenamePreservesAgentIdentityRevisionAndExplicitToolSelection()
    {
        var fixture = new Fixture();
        await fixture.Seeder.SeedAsync();
        var root = Assert.Single(fixture.Agents, a => a.Id == ToDotAgentDefinitions.ToDotId);
        var topic = Assert.Single(fixture.Agents, a => a.Id == ToDotAgentDefinitions.TopicId);
        root.AgentName = root.ShortName = "Dot";
        root.Content = "My custom instructions. Use list_dot_tasks and [Dot task result ...].";
        topic.AgentName = "Dot/Topic Agent";
        topic.Content = "My topic instructions. Use report_to_dot.";
        var bindingId = Guid.NewGuid();
        var binding = Assert.Single(root.McpServerBindings, b => b.IsToDotServer);
        binding.ServerName = "Built-in Dot";
        binding.BindingId = bindingId;
        binding.Enabled = true;
        binding.SelectAllTools = false;
        binding.SelectedTools = ["list_dot_tasks"];
        var topicBinding = Assert.Single(topic.McpServerBindings, b => b.IsToDotServer);
        topicBinding.ServerName = "Built-in Dot";
        topicBinding.SelectAllTools = false;
        topicBinding.SelectedTools = ["report_to_dot"];
        var rootRevision = root.UpdatedAt;
        var topicRevision = topic.UpdatedAt;

        await fixture.Seeder.SeedAsync();
        root = Assert.Single(fixture.Agents, a => a.Id == root.Id);
        topic = Assert.Single(fixture.Agents, a => a.Id == topic.Id);
        Assert.Equal("ToDot", root.AgentName);
        Assert.Equal("ToDot", root.ShortName);
        Assert.Equal("ToDot/Topic Agent", topic.AgentName);
        Assert.Equal(rootRevision, root.UpdatedAt);
        Assert.Equal(topicRevision, topic.UpdatedAt);
        Assert.Equal("My custom instructions. Use list_todot_tasks and [ToDot task result ...].", root.Content);
        Assert.Equal("My topic instructions. Use report_to_todot.", topic.Content);
        binding = Assert.Single(root.McpServerBindings, b => b.IsToDotServer);
        Assert.Equal(bindingId, binding.BindingId);
        Assert.False(binding.SelectAllTools);
        Assert.Equal(["list_todot_tasks"], binding.SelectedTools);
        Assert.Equal(["report_to_todot"], Assert.Single(topic.McpServerBindings, b => b.IsToDotServer).SelectedTools);
        await fixture.Seeder.SeedAsync();
        Assert.Equal(rootRevision, root.UpdatedAt);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DefaultProfileUpgradeRespectsCustomizedPromptAndExistingMcpSelection(bool customized, bool explicitlyDisabled)
    {
        var fixture = new Fixture();
        var assistant = new AgentTemplateDefinition
        {
            Id = Guid.Parse("8ded8ce4-944a-4db7-9da4-96fd3ab17638"),
            AgentName = "Default Assistant",
            Content = "You are a polite and helpful assistant. When User Profile tools are available, use them to retrieve relevant user preferences. Update the profile only when explicitly requested by the user. Do not store conversation history, temporary instructions, secrets, or project knowledge in the user profile.",
            Summary = "My summary",
            ModelName = "my-selected-model"
        };
        if (customized)
            assistant.Content += " My custom instruction.";
        if (explicitlyDisabled)
            assistant.McpServerBindings = [new McpServerSessionBinding
            {
                ServerId = BuiltInUserProfileMcpServerTools.Descriptor.Id,
                Enabled = false, SelectAllTools = false, SelectedTools = ["profile_get"]
            }];
        var previousInstructions = assistant.Content;
        fixture.Agents.Add(assistant);

        await fixture.Seeder.SeedAsync();
        var migrated = Assert.Single(fixture.Agents, agent => agent.Id == assistant.Id);
        Assert.Equal("my-selected-model", migrated.ModelName);
        Assert.Equal("My summary", migrated.Summary);
        if (customized || explicitlyDisabled)
        {
            Assert.Equal(previousInstructions, migrated.Content);
            if (explicitlyDisabled)
                Assert.False(Assert.Single(migrated.McpServerBindings).Enabled);
            else
                Assert.Empty(migrated.McpServerBindings);
        }
        else
        {
            AssertDefaultProfileBinding(migrated);
            migrated.McpServerBindings.Clear(); // User removed the binding.
            await fixture.Seeder.SeedAsync();
            Assert.Empty(Assert.Single(fixture.Agents, agent => agent.Id == assistant.Id).McpServerBindings);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AutonomyUpgradeMigratesOnlyStockPromptAndProfileSelection(bool customized, bool explicitlyDisabled)
    {
        var fixture = new Fixture();
        await fixture.Seeder.SeedAsync();
        var assistant = Assert.Single(fixture.Agents, agent => agent.AgentName == "Default Assistant");
        assistant.Content = assistant.Content.Split("\n\n", StringSplitOptions.None)[0];
        assistant.McpServerBindings.RemoveAll(b => !b.Matches(BuiltInUserProfileMcpServerTools.Descriptor));
        assistant.ModelName = "my-model";
        if (customized)
            assistant.Content += " My own instruction.";
        if (explicitlyDisabled)
            assistant.McpServerBindings[0].Enabled = false;
        var previousContent = assistant.Content;
        await fixture.Seeder.SeedAsync();
        var migrated = Assert.Single(fixture.Agents, a => a.Id == assistant.Id);
        Assert.Equal("my-model", migrated.ModelName);
        if (customized || explicitlyDisabled)
        {
            Assert.Equal(previousContent, migrated.Content);
            Assert.Single(migrated.McpServerBindings);
            Assert.Equal(!explicitlyDisabled, migrated.McpServerBindings[0].Enabled);
        }
        else
        {
            AssertDefaultProfileBinding(migrated);
            migrated.McpServerBindings.RemoveAll(b => b.Matches(BuiltInChatContextMcpServerTools.Descriptor));
            var revision = migrated.UpdatedAt;
            await fixture.Seeder.SeedAsync();
            var reloaded = Assert.Single(fixture.Agents, a => a.Id == assistant.Id);
            Assert.Equal(revision, reloaded.UpdatedAt);
            Assert.DoesNotContain(reloaded.McpServerBindings, b => b.Matches(BuiltInChatContextMcpServerTools.Descriptor));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task McpManagerUpgradePreservesCustomConfiguration(bool customized)
    {
        var fixture = new Fixture();
        await fixture.Seeder.SeedAsync();
        var assistant = Assert.Single(fixture.Agents, agent => agent.AgentName == "Default Assistant");
        assistant.Content = assistant.Content.Split("\n\nWhen the user asks to connect", StringSplitOptions.None)[0];
        assistant.McpServerBindings.RemoveAll(b => b.Matches(BuiltInMcpManagerTools.Descriptor));
        if (customized)
            assistant.Content += " My custom rule.";
        await fixture.Seeder.SeedAsync();
        var refreshed = Assert.Single(fixture.Agents, agent => agent.Id == assistant.Id);
        if (customized)
        {
            Assert.DoesNotContain(refreshed.McpServerBindings, b => b.Matches(BuiltInMcpManagerTools.Descriptor));
            return;
        }
        AssertDefaultProfileBinding(refreshed);
        refreshed.McpServerBindings.RemoveAll(b => b.Matches(BuiltInMcpManagerTools.Descriptor));
        await fixture.Seeder.SeedAsync();
        Assert.DoesNotContain(Assert.Single(fixture.Agents, agent => agent.Id == assistant.Id).McpServerBindings,
            b => b.Matches(BuiltInMcpManagerTools.Descriptor));
    }

    private static void AssertDefaultProfileBinding(AgentTemplateDefinition assistant)
    {
        var binding = Assert.Single(assistant.McpServerBindings, b => b.Matches(BuiltInUserProfileMcpServerTools.Descriptor));
        Assert.Equal(4, assistant.McpServerBindings.Count);
        var manager = Assert.Single(assistant.McpServerBindings, b => b.Matches(BuiltInMcpManagerTools.Descriptor));
        Assert.True(manager.Enabled);
        Assert.False(manager.SelectAllTools);
        Assert.Equal(new[] { "search_mcp_servers", "connect_mcp_server" }, manager.SelectedTools);
        var context = Assert.Single(assistant.McpServerBindings, b => b.Matches(BuiltInChatContextMcpServerTools.Descriptor));
        Assert.True(context.Enabled);
        Assert.False(context.SelectAllTools);
        Assert.Equal(new[] { "mark", "rewind" }, context.SelectedTools);
        var schedule = Assert.Single(assistant.McpServerBindings, b => b.Matches(BuiltInScheduledTasksMcpServerTools.Descriptor));
        Assert.True(schedule.Enabled);
        Assert.False(schedule.SelectAllTools);
        Assert.Equal(new[] { "schedule", "list_schedules", "cancel_schedule" }, schedule.SelectedTools);
        Assert.True(binding.Enabled);
        Assert.False(binding.SelectAllTools);
        Assert.Equal(new[] { "profile_get_all", "profile_set" }, binding.SelectedTools);
        Assert.Contains("profile_get_all once", assistant.Content);
        Assert.Contains("explicitly introduces", assistant.Content);
    }

    [Fact]
    public async Task UpgradeRetiresOnlyUnchangedUnusedSamplesAndRefreshesUnchangedCurrentAgents()
    {
        var fixture = new Fixture();
        var legacyPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", "demo-agent-catalog-before.json"));
        var agents = JsonSerializer.Deserialize<List<AgentTemplateDefinition>>(
            await File.ReadAllTextAsync(legacyPath, TestContext.Current.CancellationToken),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var retired = agents.Single(a => a.Id == RustId);
        Assert.True(DemoAgentCatalogMigration.IsRetired(retired));
        var customized = retired.Clone();
        customized.EnableDynamicToolSelection = true;
        Assert.False(DemoAgentCatalogMigration.IsRetired(customized));
        customized.EnableDynamicToolSelection = false;
        customized.DynamicToolEmbeddingModel = "bge-m3";
        Assert.False(DemoAgentCatalogMigration.IsRetired(customized));
        var code = agents.Single(a => a.Id == CodeId);
        code.BackgroundAgentIds.Add(ReadmeId);
        agents.Single(a => a.Id == ChefId).Content += "\nMy personal cooking notes.";
        var custom = new AgentTemplateDefinition { AgentName = "My background-agent tester", Content = "Custom instructions", BackgroundAgentIds = [TranslatorId] };
        fixture.Agents.AddRange(agents);
        fixture.Agents.Add(new AgentTemplateDefinition
        {
            Id = Guid.Parse("2e8a9f16-d8a6-40ee-9545-c5f84fc18f50"),
            AgentName = "Programming/C# Code Assistant",
            Content = "You are a coding assistant. Help the user write and understand code. When User Profile tools are available, use them to retrieve relevant user preferences. Update the profile only when explicitly requested by the user. Do not store conversation history, temporary instructions, secrets, or project knowledge in the user profile.",
            BackgroundAgentIds = [ReadmeId]
        });
        fixture.Agents.Add(custom);
        fixture.WorkflowReferences = [new SavedWorkflowDefinition { SourceCode = $".UseAgentById(\"{EvansId:D}\")" }];
        await fixture.Seeder.SeedAsync();

        Assert.DoesNotContain(fixture.Agents, a => a.Id == RustId);
        Assert.Single(fixture.Agents, a => a.AgentName == "Programming/C# Code Assistant");
        Assert.Contains(fixture.Agents, a => a.Id == ChefId && a.Content.Contains("My personal cooking notes."));
        Assert.Contains(fixture.Agents, a => a.Id == TranslatorId);
        Assert.Contains(fixture.Agents, a => a.Id == EvansId);
        Assert.Contains(fixture.Agents, a => a.Id == custom.Id);
        var updated = Assert.Single(fixture.Agents, a => a.Id == CodeId);
        Assert.True(updated.EnableShell);
        Assert.Empty(updated.McpServerBindings);
        Assert.Contains("staged philosophical battle", Assert.Single(fixture.Agents, a => a.Id == KantId).Content);

        // A later customized current agent and used retired agents survive routine starts.
        updated.Content += "\nMy project-specific instruction.";
        updated.BackgroundAgentIds.Clear();
        await fixture.Seeder.SeedAsync();
        Assert.Contains("My project-specific instruction.", Assert.Single(fixture.Agents, a => a.Id == CodeId).Content);
        Assert.Empty(Assert.Single(fixture.Agents, a => a.Id == CodeId).BackgroundAgentIds);
        await fixture.Seeder.RestoreSeededAsync();
        Assert.DoesNotContain("My project-specific instruction.", Assert.Single(fixture.Agents, a => a.Id == CodeId).Content);
        Assert.Contains(fixture.Agents, a => a.Id == ChefId);
        Assert.Contains(fixture.Agents, a => a.Id == EvansId);
    }

    [Fact]
    public async Task UpgradePreservesRetiredTemplateAuthorizedForToDot()
    {
        var fixture = new Fixture();
        var legacyPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", "demo-agent-catalog-before.json"));
        fixture.Agents.AddRange(JsonSerializer.Deserialize<List<AgentTemplateDefinition>>(await File.ReadAllTextAsync(legacyPath, TestContext.Current.CancellationToken), new JsonSerializerOptions(JsonSerializerDefaults.Web))!);
        fixture.Settings.ToDotRouting.AgentTemplateIds.Add(RustId);
        await fixture.Seeder.SeedAsync();
        Assert.Contains(fixture.Agents, agent => agent.Id == RustId);
    }

    [Fact]
    public async Task EmptyExternalSeedDoesNotInventConnectionsAndPreservesExistingExternalConfiguration()
    {
        var fixture = new Fixture();
        List<McpServerConfig> external = [];
        var repo = new Mock<IMcpServerConfigRepository>();
        repo.Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => external.ToArray());
        repo.Setup(x => x.SaveAllAsync(It.IsAny<List<McpServerConfig>>(), It.IsAny<CancellationToken>()))
            .Callback<List<McpServerConfig>, CancellationToken>((values, _) => external = values.ToList())
            .Returns(Task.CompletedTask);
        var seeder = new McpServerConfigSeeder(repo.Object, new ConfigurationBuilder().Build(), fixture.Environment,
            NullLogger<McpServerConfigSeeder>.Instance);
        await seeder.SeedAsync();
        Assert.Empty(external);
        Assert.Equal(11, BuiltInMcpServerCatalog.Definitions.Count);
        var user = new McpServerConfig { Id = Guid.NewGuid(), Name = "My own MCP", Command = "my-own-mcp" };
        external.Add(user);
        await seeder.SeedAsync();
        Assert.Same(user, Assert.Single(external));
    }

    private sealed class Fixture
    {
        public List<AgentTemplateDefinition> Agents { get; private set; } = [];
        public List<FileAccessProviderProfile> Profiles { get; private set; } = [];
        public IReadOnlyCollection<SavedWorkflowDefinition> WorkflowReferences { get; set; } = [];
        public UserSettings Settings { get; } = new();
        public IHostEnvironment Environment { get; }
        public AgentTemplateSeeder Seeder { get; }

        public Fixture()
        {
            var apiRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ChatClient.Api"));
            Environment = new StubEnvironment(apiRoot);
            var agentRepo = new Mock<IAgentTemplateRepository>();
            agentRepo.Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => Agents.ToArray());
            agentRepo.Setup(x => x.SaveAllAsync(It.IsAny<List<AgentTemplateDefinition>>(), It.IsAny<CancellationToken>()))
                .Callback<List<AgentTemplateDefinition>, CancellationToken>((values, _) => Agents = values.ToList()).Returns(Task.CompletedTask);
            var fileRepo = new Mock<IFileAccessProviderProfileRepository>();
            fileRepo.Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => Profiles.ToArray());
            fileRepo.Setup(x => x.SaveAllAsync(It.IsAny<List<FileAccessProviderProfile>>(), It.IsAny<CancellationToken>()))
                .Callback<List<FileAccessProviderProfile>, CancellationToken>((values, _) => Profiles = values.ToList()).Returns(Task.CompletedTask);
            fileRepo.Setup(x => x.MutateAsync(It.IsAny<Func<List<FileAccessProviderProfile>, Task<bool>>>(), It.IsAny<CancellationToken>()))
                .Returns(async (Func<List<FileAccessProviderProfile>, Task<bool>> mutation, CancellationToken _) =>
                {
                    var profiles = Profiles.ToList();
                    if (await mutation(profiles))
                        Profiles = profiles;
                });
            var workflowRepo = new Mock<IWorkflowDefinitionRepository>();
            workflowRepo.Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => WorkflowReferences);
            var settingsRepo = new Mock<IUserSettingsRepository>();
            settingsRepo.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Settings);
            Seeder = new AgentTemplateSeeder(agentRepo.Object, new ConfigurationBuilder().Build(), Environment,
                NullLogger<AgentTemplateSeeder>.Instance, fileRepo.Object, workflowRepo.Object, userSettingsRepository: settingsRepo.Object);
        }
    }

    private sealed class StubEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "ChatClient.Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
