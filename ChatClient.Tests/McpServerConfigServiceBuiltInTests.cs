using ChatClient.Api.Services;
using ChatClient.Api.Services.BuiltIn;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ChatClient.Tests;

public class McpServerConfigServiceBuiltInTests
{
    [Fact]
    public async Task GetAllAsync_EmptyStorage_AddsBuiltInServers()
    {
        await using var fixture = new TestFixture();
        var service = fixture.CreateService();

        var servers = await service.GetAllAsync();

        Assert.Equal(BuiltInMcpServerCatalog.Definitions.Count, servers.Count);
        foreach (var definition in BuiltInMcpServerCatalog.Definitions)
        {
            var server = Assert.Single(servers, s => s.Id == definition.Id);
            Assert.IsAssignableFrom<IBuiltInMcpServerDescriptor>(server);
            Assert.Equal(definition.Name, server.Name);
        }

        var keys = BuiltInMcpServerCatalog.Definitions.Select(static definition => definition.Key).ToArray();
        Assert.DoesNotContain("built-in-formatted-time", keys);
        Assert.DoesNotContain("built-in-document-intake", keys);
        Assert.DoesNotContain("built-in-knowledge-book", keys);
        Assert.Contains("built-in-time", keys);
        Assert.DoesNotContain("built-in-markdown-document", keys);
        Assert.Null(await service.GetByIdAsync(McpServerSessionBinding.RetiredMarkdownServerId));
        Assert.Contains("built-in-user-memory", keys);
    }

    [Fact]
    public async Task GetAllAsync_LegacyMarkdownRegistration_RemovesOnlyRetiredRegistration()
    {
        await using var fixture = new TestFixture();
        var service = fixture.CreateService();
        var externalId = Guid.NewGuid();
        await File.WriteAllTextAsync(fixture.StoragePath, System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new McpServerConfig
            {
                Id = McpServerSessionBinding.RetiredMarkdownServerId,
                Name = McpServerSessionBinding.RetiredMarkdownServerName,
                IsBuiltIn = true,
                BuiltInKey = McpServerSessionBinding.RetiredMarkdownServerKey
            },
            new McpServerConfig { Id = externalId, Name = "External", Command = "external-mcp" }
        }), TestContext.Current.CancellationToken);
        var servers = await service.GetAllAsync();
        Assert.DoesNotContain(servers, server => server.Id == McpServerSessionBinding.RetiredMarkdownServerId);
        Assert.Contains(servers, server => server.Id == externalId);
        Assert.Null(await service.GetByIdAsync(McpServerSessionBinding.RetiredMarkdownServerId));
    }

    [Fact]
    public async Task DeleteAsync_BuiltInServer_Throws()
    {
        await using var fixture = new TestFixture();
        var service = fixture.CreateService();
        var builtIn = BuiltInMcpServerCatalog.Definitions.First();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteAsync(builtIn.Id!.Value));

        Assert.Contains("cannot be deleted", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateAsync_BuiltInServer_Throws()
    {
        await using var fixture = new TestFixture();
        var service = fixture.CreateService();
        var builtIn = BuiltInMcpServerCatalog.Definitions.First();
        var externalLikeBuiltIn = new ChatClient.Domain.Models.McpServerConfig
        {
            Id = builtIn.Id,
            Name = "Hacked Name",
            Command = "should-not-be-saved"
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(externalLikeBuiltIn));

        Assert.Contains("cannot be edited", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateAsync_NormalizesOverrideDefinitions()
    {
        await using var fixture = new TestFixture();
        var service = fixture.CreateService();
        var serverId = Guid.NewGuid();

        var config = new McpServerConfig
        {
            Id = serverId,
            Name = "SQL MCP",
            Command = "sql-mcp",
            OverrideDefinitions =
            [
                new McpOverrideDefinition
                {
                    Key = " connectionString ",
                    Label = "",
                    Description = "  main connection string  ",
                    Kind = "STRING",
                    Required = true,
                    Secret = true
                }
            ]
        };

        await service.CreateAsync(config);
        var savedServer = Assert.IsType<McpServerConfig>(await service.GetByIdAsync(serverId));
        var definition = Assert.Single(savedServer.OverrideDefinitions);

        Assert.False(savedServer.PassSessionBindingArgument);
        Assert.Equal("connectionString", definition.Key);
        Assert.Equal("connectionString", definition.Label);
        Assert.Equal("main connection string", definition.Description);
        Assert.Equal("string", definition.Kind);
        Assert.True(definition.Required);
        Assert.True(definition.Secret);
    }

    [Fact]
    public async Task CreateAsync_DuplicateOverrideDefinitionKeys_Throws()
    {
        await using var fixture = new TestFixture();
        var service = fixture.CreateService();

        var config = new McpServerConfig
        {
            Name = "Duplicate Override MCP",
            Command = "dup-mcp",
            OverrideDefinitions =
            [
                new McpOverrideDefinition { Key = "path" },
                new McpOverrideDefinition { Key = "PATH" }
            ]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(config));

        Assert.Contains("Duplicate override definition key", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class TestFixture : IAsyncDisposable
    {
        private readonly string _tempFilePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        private readonly ILoggerFactory _loggerFactory = LoggerFactory.Create(static _ => { });

        public string StoragePath => _tempFilePath;

        public McpServerConfigService CreateService()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["McpServers:FilePath"] = _tempFilePath
                })
                .Build();

            var repository = new McpServerConfigRepository(
                configuration,
                _loggerFactory.CreateLogger<McpServerConfigRepository>());

            return new McpServerConfigService(repository);
        }

        public ValueTask DisposeAsync()
        {
            if (File.Exists(_tempFilePath))
            {
                File.Delete(_tempFilePath);
            }

            _loggerFactory.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
