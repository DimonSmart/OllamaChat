using ChatClient.Api.Services;
using ChatClient.Api.Services.BuiltIn;
using ChatClient.Domain.Models;
using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Text;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class McpRegistryConnectionTests
{
    private const string Server = """
        {"name":"io.github.github/github-mcp-server","title":"GitHub","description":"Manage repositories",
         "repository":{"url":"https://github.com/github/github-mcp-server"},"version":"2.4.2",
         "remotes":[{"type":"streamable-http","url":"https://api.githubcopilot.com/mcp/",
         "headers":[{"name":"Authorization","isSecret":true,"description":"Access token"}]}]}
        """;

    [Fact]
    public async Task RegistrySearchAndResolutionUseStandardMetadata()
    {
        using var http = new HttpClient(new RegistryHandler());
        var registry = new McpRegistryService(http);
        var token = TestContext.Current.CancellationToken;
        var found = Assert.Single(await registry.SearchAsync("github", token));
        Assert.Equal("io.github.github/github-mcp-server", found.Id);
        Assert.True(found.SupportsRemote);
        var remote = await registry.ResolveAsync(found.Id, token);
        Assert.Equal("https://api.githubcopilot.com/mcp/", remote.Endpoint);
        Assert.True(Assert.Single(remote.Headers).Secret);
    }

    [Fact]
    public void CredentialIsNotPersistedInPlainTextAndIsSpecificToEndpoint()
    {
        var factory = new McpRemoteTransportFactory(new EphemeralDataProtectionProvider());
        var config = new McpServerConfig
        {
            Name = "GitHub",
            RegistryServerId = "io.github.github/github-mcp-server",
            Sse = "https://api.githubcopilot.com/mcp/",
            UseStreamableHttp = true
        };
        factory.SetHeader(config, "Authorization", "Bearer test-secret");
        Assert.DoesNotContain("test-secret", JsonSerializer.Serialize(config));
        Assert.NotEmpty(config.ProtectedHttpHeaders);
        config.Sse = "https://example.com/mcp";
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => factory.Create(config));
        Assert.Throws<InvalidOperationException>(() => factory.SetHeader(config, "Host", "elsewhere"));
    }

    [Fact]
    public async Task ProbeUsesProtectedTokenOnMcpRequests()
    {
        var handler = new RemoteHandler();
        var factory = new McpRemoteTransportFactory(new EphemeralDataProtectionProvider(), () => new HttpClient(handler));
        var config = new McpServerConfig
        {
            Name = "Example",
            RegistryServerId = "com.example/mcp",
            Sse = "https://example.com/mcp",
            UseStreamableHttp = true
        };
        factory.SetHeader(config, "Authorization", "Bearer test-secret");
        var tools = await factory.ProbeAsync(config, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "lookup" }, tools);
        Assert.Contains("tools/list", handler.Methods);
    }

    [Theory]
    [InlineData("http://example.com/mcp")]
    [InlineData("https://127.0.0.1/mcp")]
    [InlineData("https://example.com@evil.example/mcp")]
    [InlineData("https://localhost/mcp")]
    public void RegistryRejectsUnsafeEndpoints(string endpoint) =>
        Assert.Throws<InvalidOperationException>(() => McpRemoteTransportFactory.ValidateEndpoint(endpoint));

    [Fact]
    public async Task McpManagerExposesNoCredentialParameters()
    {
        await using var host = new BuiltInMcpTestHost();
        var client = await host.ConnectAsync(new McpServerSessionBinding { ServerId = BuiltInMcpManagerTools.Descriptor.Id });
        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        var connect = Assert.Single(tools, x => x.Name == "connect_mcp_server");
        Assert.Equal(new[] { "serverId" }, connect.JsonSchema.GetProperty("properties").EnumerateObject().Select(x => x.Name).ToArray());
        var denied = await client.CallToolAsync("connect_mcp_server", new Dictionary<string, object?> { ["serverId"] = "io.github.github/github-mcp-server" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(denied.IsError);
    }

    private sealed class RemoteHandler : HttpMessageHandler
    {
        public List<string> Methods { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("test-secret", request.Headers.Authorization?.Parameter);
            if (request.Method != HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var body = doc.RootElement;
            var method = body.GetProperty("method").GetString()!;
            Methods.Add(method);
            if (!body.TryGetProperty("id", out var id))
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            var result = method switch
            {
                "initialize" => "{\"protocolVersion\":\"2025-11-25\",\"serverInfo\":{\"name\":\"Fixture\",\"version\":\"1.0\"},\"capabilities\":{\"tools\":{}}}",
                "tools/list" => "{\"tools\":[{\"name\":\"lookup\",\"description\":\"Lookup\",\"inputSchema\":{\"type\":\"object\"}}]}",
                _ => null
            };
            var payload = "{\"jsonrpc\":\"2.0\",\"id\":" + id.GetRawText() + (result is null
                ? ",\"error\":{\"code\":-32601,\"message\":\"Method not found\"}}"
                : ",\"result\":" + result + "}");
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class RegistryHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("registry.modelcontextprotocol.io", request.RequestUri!.Host);
            var json = request.RequestUri.AbsolutePath.EndsWith("/versions/latest")
                ? "{\"server\":" + Server + "}"
                : "{\"servers\":[{\"server\":" + Server + "}],\"metadata\":{}}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
