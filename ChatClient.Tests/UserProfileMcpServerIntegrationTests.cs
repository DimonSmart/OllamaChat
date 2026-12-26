using ChatClient.Api.Services.BuiltIn;
using ChatClient.Domain.Models;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class UserProfileMcpServerIntegrationTests
{
    [Fact]
    public async Task UserProfileServer_ExposesExactlyThreeTools_AndPersistsAfterRestart()
    {
        await using var fixture = new UserProfileMcpFixture();
        var client = await fixture.CreateClientAsync();
        var tools = (await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken))
            .ToDictionary(static tool => tool.Name, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(3, tools.Count);
        Assert.Equal(new[] { "profile_get", "profile_get_all", "profile_set" },
            tools.Keys.OrderBy(static name => name, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("prefs_get", tools.Keys);
        Assert.DoesNotContain("memory_remember", tools.Keys);

        var missing = GetStructuredContent(await CallToolAsync(tools["profile_get"],
            new() { ["key"] = "unknown" }));
        Assert.False(GetProperty(missing, "exists").GetBoolean());
        Assert.Equal(JsonValueKind.Null, GetProperty(missing, "value").ValueKind);

        var empty = GetStructuredContent(await CallToolAsync(tools["profile_get_all"], []));
        Assert.Empty(GetProperty(empty, "values").EnumerateObject());

        var set = GetStructuredContent(await CallToolAsync(tools["profile_set"],
            new() { ["key"] = " DisplayName ", ["value"] = " Dmitry " }));
        Assert.False(GetProperty(set, "deleted").GetBoolean());
        Assert.Equal("Dmitry", GetProperty(set, "value").GetString());

        client = await fixture.RecreateClientAsync();
        tools = (await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken))
            .ToDictionary(static tool => tool.Name, StringComparer.OrdinalIgnoreCase);
        var stored = GetStructuredContent(await CallToolAsync(tools["profile_get"],
            new() { ["key"] = "displayname" }));
        Assert.True(GetProperty(stored, "exists").GetBoolean());
        Assert.Equal("Dmitry", GetProperty(stored, "value").GetString());

        var all = GetStructuredContent(await CallToolAsync(tools["profile_get_all"], []));
        Assert.Equal("Dmitry", GetProperty(GetProperty(all, "values"), "DisplayName").GetString());

        var deletion = GetStructuredContent(await CallToolAsync(tools["profile_set"],
            new() { ["key"] = "DISPLAYNAME", ["value"] = " " }));
        Assert.True(GetProperty(deletion, "deleted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, GetProperty(deletion, "value").ValueKind);
        await CallToolAsync(tools["profile_set"], new() { ["key"] = "displayName", ["value"] = null });

        var after = GetStructuredContent(await CallToolAsync(tools["profile_get_all"], []));
        Assert.Empty(GetProperty(after, "values").EnumerateObject());
        var raw = await File.ReadAllTextAsync(fixture.ProfilePath, TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(raw);
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
    }

    [Fact]
    public async Task ProfileSet_RejectsOversizedValueWithoutChangingProfile()
    {
        await using var fixture = new UserProfileMcpFixture();
        var client = await fixture.CreateClientAsync();
        var tools = (await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken))
            .ToDictionary(static tool => tool.Name, StringComparer.OrdinalIgnoreCase);
        await CallToolAsync(tools["profile_set"], new() { ["key"] = "name", ["value"] = "Alice" });
        var before = await File.ReadAllTextAsync(fixture.ProfilePath, TestContext.Current.CancellationToken);

        var rejected = await CallToolAsync(tools["profile_set"],
            new() { ["key"] = "name", ["value"] = new string('x', UserProfileStore.MaxCharacters) });

        Assert.True(GetProperty(rejected, "isError").GetBoolean());
        Assert.Contains("4096", rejected.ToString());
        Assert.Equal(before, await File.ReadAllTextAsync(fixture.ProfilePath, TestContext.Current.CancellationToken));
    }

    private static async Task<JsonElement> CallToolAsync(McpClientTool tool, Dictionary<string, object?> arguments)
    {
        var result = await tool.CallAsync(arguments, null, null);
        return JsonSerializer.SerializeToElement(result);
    }

    private static JsonElement GetStructuredContent(JsonElement toolResult)
    {
        if (TryGetProperty(toolResult, "structuredContent", out var structured))
            return TryGetProperty(structured, "result", out var result) ? result : structured;
        throw new Xunit.Sdk.XunitException($"Tool result has no structuredContent: {toolResult}");
    }

    private static JsonElement GetProperty(JsonElement element, string name)
    {
        if (TryGetProperty(element, name, out var value))
            return value;
        throw new Xunit.Sdk.XunitException($"Property '{name}' missing: {element}");
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private sealed class UserProfileMcpFixture : IAsyncDisposable
    {
        private readonly DirectoryInfo _storageRoot = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "user-profile-mcp", Guid.NewGuid().ToString("N")));
        private readonly BuiltInMcpTestHost _host;

        public UserProfileMcpFixture() =>
            _host = new(services => services.AddSingleton(new UserProfileStore(ProfilePath)));

        public string ProfilePath => Path.Combine(_storageRoot.FullName, "UserData", "user_profile.json");

        public async Task<McpClient> CreateClientAsync()
        {
            var binding = new McpServerSessionBinding
            {
                ServerId = BuiltInUserProfileMcpServerTools.Descriptor.Id
            };

            return await _host.ConnectAsync(binding);
        }

        public async Task<McpClient> RecreateClientAsync()
        {
            await _host.DisconnectAsync();
            return await CreateClientAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _host.DisposeAsync();
            if (_storageRoot.Exists)
                _storageRoot.Delete(recursive: true);
        }
    }
}
