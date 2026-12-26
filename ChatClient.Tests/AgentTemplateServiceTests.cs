using ChatClient.Api.Services;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Text.RegularExpressions;

namespace ChatClient.Tests;

public class AgentTemplateServiceTests
{
    [Fact]
    public async Task DefaultSandboxProfileIsOptionalAndPersistsAcrossTemplateReload()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, "[]");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["AgentTemplates:FilePath"] = tempFile }).Build();
            using var loggerFactory = new LoggerFactory();
            AgentTemplateService NewService() => new(new AgentTemplateRepository(config, loggerFactory.CreateLogger<AgentTemplateRepository>()));
            var template = new AgentTemplateDefinition { AgentName = "Coding", EnableShell = true, Content = "Inspect files." };
            await NewService().CreateAsync(template);
            Assert.Null((await NewService().GetByIdAsync(template.Id))!.DefaultSandboxProfileId);
            var profileId = Guid.NewGuid();
            var edited = (await NewService().GetByIdAsync(template.Id))!.Clone();
            edited.DefaultSandboxProfileId = profileId;
            await NewService().UpdateAsync(edited);
            var reopened = (await NewService().GetByIdAsync(template.Id))!;
            Assert.Equal(profileId, reopened.DefaultSandboxProfileId);
            Assert.Equal(profileId, reopened.Clone().DefaultSandboxProfileId);
        }
        finally { File.Delete(tempFile); }
    }

    [Fact]
    public async Task CreatePrompt_AssignsUniqueIdWhenCallerSendsEmptyGuid()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, "[]");
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AgentTemplates:FilePath"] = tempFile
                })
                .Build();

            var repoLogger = new LoggerFactory().CreateLogger<AgentTemplateRepository>();
            var repository = new AgentTemplateRepository(config, repoLogger);
            var service = new AgentTemplateService(repository);

            var prompt = new AgentTemplateDefinition
            {
                Id = Guid.Empty,
                AgentName = "Browser interactor",
                Summary = "Drives the browser tools for navigation and extraction.",
                Content = "Use the browser tools."
            };

            await service.CreateAsync(prompt);

            Assert.NotEqual(Guid.Empty, prompt.Id);

            var repoReloadedLogger = new LoggerFactory().CreateLogger<AgentTemplateRepository>();
            var repositoryReloaded = new AgentTemplateRepository(config, repoReloadedLogger);
            var serviceReloaded = new AgentTemplateService(repositoryReloaded);
            var retrieved = await serviceReloaded.GetByIdAsync(prompt.Id);

            Assert.NotNull(retrieved);
            Assert.Equal("Browser interactor", retrieved!.AgentName);
            Assert.Equal("Drives the browser tools for navigation and extraction.", retrieved.Summary);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task CreateAndUpdate_NormalizeHierarchicalNamesAndRejectEmptySegments()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, "[]");
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentTemplates:FilePath"] = tempFile })
                .Build();
            using var loggerFactory = new LoggerFactory();
            var repository = new AgentTemplateRepository(config, loggerFactory.CreateLogger<AgentTemplateRepository>());
            var service = new AgentTemplateService(repository);
            var agent = new AgentTemplateDefinition { AgentName = " A / B ", Content = "Test" };
            await service.CreateAsync(agent);
            var id = agent.Id;
            Assert.Equal("A/B", (await service.GetByIdAsync(id))!.AgentName);
            agent.AgentName = " C / D / E ";
            await service.UpdateAsync(agent);
            Assert.Equal("C/D/E", (await service.GetByIdAsync(id))!.AgentName);
            agent.AgentName = "C//E";
            await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(agent));
            await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(
                new AgentTemplateDefinition { AgentName = "/bad", Content = "Test" }));
            var reloaded = new AgentTemplateService(new AgentTemplateRepository(config,
                loggerFactory.CreateLogger<AgentTemplateRepository>()));
            Assert.Equal("C/D/E", (await reloaded.GetByIdAsync(id))!.AgentName);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task GetByIdAsync_DoesNotPersistBindingIdsForExistingBindingsWithoutIds()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, """
[
  {
    "Id": "24d79938-c3a3-44ae-86ed-22e4f43d9c35",
    "AgentName": "Test",
    "Content": "Test content",
    "ModelName": "test-model",
    "LlmId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "FunctionSettings": {
      "AutoSelectCount": 3
    },
    "McpServerBindings": [
      {
        "ServerName": "srv",
        "Enabled": true,
        "SelectAllTools": false,
        "SelectedTools": [
          "fn1",
          "fn2"
        ],
        "Roots": [],
        "Parameters": {}
      }
    ]
  }
]
""");
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AgentTemplates:FilePath"] = tempFile
                })
                .Build();

            var repoLogger = new LoggerFactory().CreateLogger<AgentTemplateRepository>();
            var repository = new AgentTemplateRepository(config, repoLogger);
            var service = new AgentTemplateService(repository);
            var retrieved = await service.GetByIdAsync(Guid.Parse("24d79938-c3a3-44ae-86ed-22e4f43d9c35"));

            Assert.NotNull(retrieved);
            Assert.Equal("test-model", retrieved!.ModelName);
            Assert.Equal(Guid.Parse("3fa85f64-5717-4562-b3fc-2c963f66afa6"), retrieved.LlmId);
            var binding = Assert.Single(retrieved.McpServerBindings);
            Assert.Null(binding.BindingId);
            Assert.Equal("srv", binding.ServerName);
            Assert.False(binding.SelectAllTools);
            Assert.Equal(["fn1", "fn2"], binding.SelectedTools);

            var persistedJson = await File.ReadAllTextAsync(tempFile, cancellationToken: TestContext.Current.CancellationToken);
            Assert.DoesNotContain("\"BindingId\"", persistedJson);

            await service.UpdateAsync(retrieved);
            persistedJson = await File.ReadAllTextAsync(tempFile, cancellationToken: TestContext.Current.CancellationToken);
            Assert.DoesNotContain("\"FunctionSettings\"", persistedJson);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task CreatePrompt_PersistsMcpServerBindings()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, "[]");
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AgentTemplates:FilePath"] = tempFile
                })
                .Build();

            var repoLogger = new LoggerFactory().CreateLogger<AgentTemplateRepository>();
            var repository = new AgentTemplateRepository(config, repoLogger);
            var service = new AgentTemplateService(repository);
            var bindingId = Guid.NewGuid();
            var serverId = Guid.NewGuid();

            var prompt = new AgentTemplateDefinition
            {
                AgentName = "Test MCP",
                Content = "Test content",
                McpServerBindings =
                [
                    new McpServerSessionBinding
                    {
                        BindingId = bindingId,
                        ServerId = serverId,
                        ServerName = "Built-in Markdown Document MCP Server",
                        DisplayName = "Docs",
                        Enabled = true,
                        SelectAllTools = false,
                        SelectedTools = ["doc_search_sections"],
                        Roots = ["C:\\workspace"],
                        Parameters = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["sourceFile"] = "C:\\docs\\csharp.md"
                        }
                    }
                ]
            };

            await service.CreateAsync(prompt);

            var repoReloadedLogger = new LoggerFactory().CreateLogger<AgentTemplateRepository>();
            var repositoryReloaded = new AgentTemplateRepository(config, repoReloadedLogger);
            var serviceReloaded = new AgentTemplateService(repositoryReloaded);
            var retrieved = await serviceReloaded.GetByIdAsync(prompt.Id);

            var binding = Assert.Single(retrieved!.McpServerBindings);
            Assert.Equal(bindingId, binding.BindingId);
            Assert.Equal(serverId, binding.ServerId);
            Assert.Equal("Docs", binding.DisplayName);
            Assert.False(binding.SelectAllTools);
            Assert.Equal(["doc_search_sections"], binding.SelectedTools);
            Assert.Equal("C:\\docs\\csharp.md", binding.Parameters["sourceFile"]);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task GetAllAsync_PreservesEmptyAndDuplicateIdsOnRead()
    {
        var tempFile = Path.GetTempFileName();
        var duplicateId = Guid.NewGuid();
        File.WriteAllText(tempFile, $$"""
[
  {
    "Id": "00000000-0000-0000-0000-000000000000",
    "AgentName": "Browser interactor",
    "Content": "First"
  },
  {
    "Id": "{{duplicateId}}",
    "AgentName": "Browser commander",
    "Content": "Second"
  },
  {
    "Id": "{{duplicateId}}",
    "AgentName": "Browser commander copy",
    "Content": "Third"
  }
]
""");

        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AgentTemplates:FilePath"] = tempFile
                })
                .Build();

            var repoLogger = new LoggerFactory().CreateLogger<AgentTemplateRepository>();
            var repository = new AgentTemplateRepository(config, repoLogger);
            var service = new AgentTemplateService(repository);

            var agents = (await service.GetAllAsync()).ToList();

            Assert.Equal(3, agents.Count);
            Assert.Single(agents, static agent => agent.Id == Guid.Empty);
            Assert.Equal(2, agents.Count(agent => agent.Id == duplicateId));

            var repoReloadedLogger = new LoggerFactory().CreateLogger<AgentTemplateRepository>();
            var repositoryReloaded = new AgentTemplateRepository(config, repoReloadedLogger);
            var persistedAgents = (await repositoryReloaded.GetAllAsync(cancellationToken: TestContext.Current.CancellationToken)).ToList();

            Assert.Single(persistedAgents, static agent => agent.Id == Guid.Empty);
            Assert.Equal(2, persistedAgents.Count(agent => agent.Id == duplicateId));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task CreateAsync_AssignsBindingIdsAcrossMultipleBindingsWithoutIds()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, "[]");

        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AgentTemplates:FilePath"] = tempFile
                })
                .Build();

            var repoLogger = new LoggerFactory().CreateLogger<AgentTemplateRepository>();
            var repository = new AgentTemplateRepository(config, repoLogger);
            var service = new AgentTemplateService(repository);
            var agent = new AgentTemplateDefinition
            {
                AgentName = "C# Code Assistant",
                Content = "Test content",
                McpServerBindings =
                [
                    new McpServerSessionBinding
                    {
                        ServerId = Guid.Parse("6d2ce2af-b2eb-4c52-b4ef-8df1bbcaf7c2"),
                        ServerName = "Built-in Markdown Document MCP Server",
                        DisplayName = "Notebook",
                        Enabled = true,
                        SelectAllTools = true,
                        SelectedTools = [],
                        Roots = [],
                        Parameters = new Dictionary<string, string?>
                        {
                            ["sourceFile"] = "CSharp.md"
                        }
                    },
                    new McpServerSessionBinding
                    {
                        ServerName = "NugetMcpServer",
                        Enabled = true,
                        SelectAllTools = false,
                        SelectedTools = ["SearchPackages", "GetClassDefinition"],
                        Roots = [],
                        Parameters = new Dictionary<string, string?>()
                    }
                ]
            };

            await service.CreateAsync(agent);

            Assert.Equal(2, agent.McpServerBindings.Count);
            Assert.All(agent.McpServerBindings, static binding =>
            {
                Assert.NotNull(binding.BindingId);
                Assert.NotEqual(Guid.Empty, binding.BindingId);
            });

            var markdownBinding = Assert.Single(
                agent.McpServerBindings,
                binding => string.Equals(binding.ServerName, "Built-in Markdown Document MCP Server", StringComparison.OrdinalIgnoreCase));
            Assert.True(markdownBinding.SelectAllTools);

            var nugetBinding = Assert.Single(
                agent.McpServerBindings,
                binding => string.Equals(binding.ServerName, "NugetMcpServer", StringComparison.OrdinalIgnoreCase));
            Assert.False(nugetBinding.SelectAllTools);
            Assert.Equal(["SearchPackages", "GetClassDefinition"], nugetBinding.SelectedTools);

            var repoReloadedLogger = new LoggerFactory().CreateLogger<AgentTemplateRepository>();
            var repositoryReloaded = new AgentTemplateRepository(config, repoReloadedLogger);
            var persistedAgent = Assert.Single(await repositoryReloaded.GetAllAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(2, persistedAgent.McpServerBindings.Count);
            Assert.All(persistedAgent.McpServerBindings, static binding =>
            {
                Assert.NotNull(binding.BindingId);
                Assert.NotEqual(Guid.Empty, binding.BindingId);
            });

            var persistedJson = await File.ReadAllTextAsync(tempFile, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(2, Regex.Matches(persistedJson, "\"BindingId\"").Count);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task UpdateAsync_NormalizesBackgroundAgentIdsAndRejectsSelfReference()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, "[]");
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentTemplates:FilePath"] = tempFile })
                .Build();
            var repository = new AgentTemplateRepository(config, new LoggerFactory().CreateLogger<AgentTemplateRepository>());
            var service = new AgentTemplateService(repository);
            var childId = Guid.NewGuid();
            var agent = new AgentTemplateDefinition
            {
                Id = Guid.NewGuid(),
                AgentName = "Coordinator",
                Content = "Delegate work.",
                BackgroundAgentIds = []
            };
            await service.CreateAsync(agent);

            agent.BackgroundAgentIds = [Guid.Empty, agent.Id, childId, childId];
            await service.UpdateAsync(agent);

            Assert.Equal([childId], agent.BackgroundAgentIds);
            var loaded = await service.GetByIdAsync(agent.Id);
            Assert.Equal([childId], loaded!.BackgroundAgentIds);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task GetByIdAsync_OldSerializedAgentHasEmptyBackgroundAgents()
    {
        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, """[{"Id":"24d79938-c3a3-44ae-86ed-22e4f43d9c35","AgentName":"Old","Content":"Old agent"}]""");
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentTemplates:FilePath"] = tempFile })
                .Build();
            var repository = new AgentTemplateRepository(config, new LoggerFactory().CreateLogger<AgentTemplateRepository>());
            var loaded = await new AgentTemplateService(repository).GetByIdAsync(Guid.Parse("24d79938-c3a3-44ae-86ed-22e4f43d9c35"));

            Assert.NotNull(loaded);
            Assert.Empty(loaded!.BackgroundAgentIds);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
