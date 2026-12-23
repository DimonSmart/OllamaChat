using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Api.Services.BuiltIn;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Moq;
using System.Collections.Concurrent;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class BuiltInMcpConnectionTests
{
    [Fact]
    public async Task BuiltInToolsRunInApplicationScopesAndOneSessionCanCloseIndependently()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var descriptor = new BuiltInMcpServerDescriptor(
            Guid.NewGuid(), "probe", "Probe", "Test the application service scope", typeof(ScopeProbeTools));
        var config = new Mock<IMcpServerConfigService>();
        config.Setup(service => service.GetAllAsync()).ReturnsAsync([descriptor]);
        var scopes = new ConcurrentDictionary<Guid, ScopeProbe>();
        await using var application = BuiltInMcpTestHost.CreateServices(services =>
        {
            services.AddSingleton(config.Object);
            services.AddScoped(_ =>
            {
                var probe = new ScopeProbe();
                scopes[probe.Id] = probe;
                return probe;
            });
        });
        await using var firstRun = application.CreateAsyncScope();
        await using var secondRun = application.CreateAsyncScope();
        var firstService = firstRun.ServiceProvider.GetRequiredService<IMcpClientService>();
        var secondService = secondRun.ServiceProvider.GetRequiredService<IMcpClientService>();
        var connections = await Task.WhenAll(
            firstService.GetMcpClientsAsync(CreateContext("first"), cancellationToken),
            secondService.GetMcpClientsAsync(CreateContext("second"), cancellationToken));
        var first = Assert.Single(connections[0]).Client;
        var second = Assert.Single(connections[1]).Client;
        var tool = Assert.Single(await first.ListToolsAsync(cancellationToken: cancellationToken));
        Assert.Equal("probe_scope", tool.Name);
        Assert.DoesNotContain(tool.JsonSchema.GetProperty("properties").EnumerateObject(), p => p.Name != "fail");

        var readings = await Task.WhenAll(ReadAsync(first), ReadAsync(second));
        Assert.Equal(("first", Environment.ProcessId), (readings[0].Binding, readings[0].ProcessId));
        Assert.Equal(("second", Environment.ProcessId), (readings[1].Binding, readings[1].ProcessId));
        Assert.NotEqual(readings[0].ScopeId, readings[1].ScopeId);
        var firstProbe = scopes[readings[0].ScopeId];
        var secondProbe = scopes[readings[1].ScopeId];
        var chatManager = application.GetRequiredService<ChatManager>();
        Assert.Same(chatManager, firstProbe.Manager);
        Assert.Same(chatManager, secondProbe.Manager);

        var failed = await first.CallToolAsync(
            tool.Name, new Dictionary<string, object?> { ["fail"] = true }, cancellationToken: cancellationToken);
        Assert.True(failed.IsError);
        Assert.Equal(readings[0], await ReadAsync(first));
        await firstRun.DisposeAsync();
        Assert.True(firstProbe.Disposed);
        Assert.False(secondProbe.Disposed);
        Assert.Equal(readings[1], await ReadAsync(second));
        Assert.Empty(chatManager.GetSessions());
        await secondService.InvalidateAsync(cancellationToken);
        Assert.True(secondProbe.Disposed);

        McpClientRequestContext CreateContext(string value) => new(
        [
            new McpServerSessionBinding
            {
                ServerId = descriptor.Id,
                Parameters = new() { ["value"] = value }
            }
        ]);

        async Task<ProbeResult> ReadAsync(McpClient client)
        {
            var result = await client.CallToolAsync(tool.Name, cancellationToken: cancellationToken);
            Assert.NotEqual(true, result.IsError);
            var content = result.StructuredContent!.Value;
            return new ProbeResult(
                content.GetProperty("scopeId").GetGuid(),
                content.GetProperty("binding").GetString(),
                content.GetProperty("processId").GetInt32());
        }
    }

    [Fact]
    public async Task BuiltInToolCanRequestElicitationThroughTheExistingPlaygroundHandler()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var descriptor = new BuiltInMcpServerDescriptor(
            Guid.NewGuid(), "elicitation-probe", "Elicitation probe", "Test the MCP callback", typeof(ElicitationProbeTools));
        var config = new Mock<IMcpServerConfigService>();
        config.Setup(service => service.GetAllAsync()).ReturnsAsync([descriptor]);
        await using var application = BuiltInMcpTestHost.CreateServices(services => services.AddSingleton(config.Object));
        await using var session = application.CreateAsyncScope();
        var clients = session.ServiceProvider.GetRequiredService<IMcpClientService>();
        var client = Assert.Single(await clients.GetMcpClientsAsync(cancellationToken: cancellationToken)).Client;
        var interaction = application.GetRequiredService<IMcpUserInteractionService>();
        using var handler = interaction.RegisterElicitationHandler(McpInteractionScope.Playground, (prompt, _) =>
        {
            Assert.Equal(descriptor.Name, prompt.ServerName);
            Assert.Equal("Please confirm.", prompt.Message);
            return Task.FromResult(McpElicitationResponse.Accept());
        });
        using var interactionScope = interaction.BeginInteractionScope(McpInteractionScope.Playground);
        var result = await client.CallToolAsync("probe_elicitation", cancellationToken: cancellationToken);
        Assert.NotEqual(true, result.IsError);
        Assert.Equal("accept", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public async Task ExplicitEmptyOrDisabledBindingsDoNotOpenRegisteredServers()
    {
        await using var application = BuiltInMcpTestHost.CreateServices();
        await using var session = application.CreateAsyncScope();
        var clients = session.ServiceProvider.GetRequiredService<IMcpClientService>();
        var token = TestContext.Current.CancellationToken;
        Assert.Empty(await clients.GetMcpClientsAsync(McpClientRequestContext.Empty, token));
        Assert.Empty(await clients.GetMcpClientsAsync(new McpClientRequestContext([
            new McpServerSessionBinding { ServerId = BuiltInTimeServerTools.Descriptor.Id, Enabled = false }
        ]), token));
        var selected = await clients.GetMcpClientsAsync(new McpClientRequestContext([
            new McpServerSessionBinding { ServerId = BuiltInTimeServerTools.Descriptor.Id }
        ]), token);
        Assert.Single(selected);
    }

    [Fact]
    public async Task RemovedMarkdownBindingDoesNotPreventOtherConnections()
    {
        await using var application = BuiltInMcpTestHost.CreateServices();
        await using var session = application.CreateAsyncScope();
        var clients = session.ServiceProvider.GetRequiredService<IMcpClientService>();
        var retired = new McpServerSessionBinding
        {
            ServerId = McpServerSessionBinding.RetiredMarkdownServerId,
            ServerName = McpServerSessionBinding.RetiredMarkdownServerName
        };
        var token = TestContext.Current.CancellationToken;
        var handles = await clients.GetMcpClientsAsync(new McpClientRequestContext([
            retired,
            new McpServerSessionBinding { ServerId = BuiltInTimeServerTools.Descriptor.Id }
        ]), token);
        var handle = Assert.Single(handles);
        Assert.Equal("get_current_time", Assert.Single(await handle.Client.ListToolsAsync(cancellationToken: token)).Name);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            clients.GetMcpClientsAsync(new McpClientRequestContext([retired], strictDiscovery: true), token));
        Assert.Contains("was removed", error.Message);
    }

    [Fact]
    public async Task TimeToolIsDiscoveredAndInvokedThroughMcp()
    {
        await using var host = new BuiltInMcpTestHost();
        var client = await host.ConnectAsync(new McpServerSessionBinding { ServerId = BuiltInTimeServerTools.Descriptor.Id });
        var tool = Assert.Single(await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("get_current_time", tool.Name);
        var result = await client.CallToolAsync(
            tool.Name, new Dictionary<string, object?> { ["timeZone"] = "UTC" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotEqual(true, result.IsError);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
        using var content = JsonDocument.Parse(text.Text);
        Assert.Equal("UTC", content.RootElement.GetProperty("timeZone").GetString());
    }

    [Fact]
    public async Task UserInteractionToolRequiresAnOpenChat()
    {
        await using var host = new BuiltInMcpTestHost();
        var token = TestContext.Current.CancellationToken;
        var client = await host.ConnectAsync(new McpServerSessionBinding
        {
            ServerId = BuiltInUserInteractionMcpServerTools.Descriptor.Id
        });
        var tool = Assert.Single(await client.ListToolsAsync(cancellationToken: token));
        Assert.Equal("ask_user", tool.Name);
        Assert.Equal("question", Assert.Single(tool.JsonSchema.GetProperty("properties").EnumerateObject()).Name);
        var result = await client.CallToolAsync(tool.Name,
            new Dictionary<string, object?> { ["question"] = "Name?" }, cancellationToken: token);
        Assert.True(result.IsError);
    }

    private sealed record ProbeResult(Guid ScopeId, string? Binding, int ProcessId);

    private sealed class ScopeProbe : IAsyncDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public ChatManager? Manager { get; set; }
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ScopeProbeTools
    {
        [McpServerTool(Name = "probe_scope", UseStructuredContent = true)]
        public static object Probe(ChatManager manager, ScopeProbe probe, McpServerSessionContext context, bool fail = false)
        {
            if (fail)
                throw new InvalidOperationException("Probe failed.");

            probe.Manager = manager;
            return new { scopeId = probe.Id, binding = context.Binding!.Parameters["value"], processId = Environment.ProcessId };
        }
    }

    private sealed class ElicitationProbeTools
    {
        [McpServerTool(Name = "probe_elicitation")]
        public static async Task<string> Probe(McpServer server, CancellationToken cancellationToken)
        {
            var result = await server.ElicitAsync(new ElicitRequestParams
            {
                Message = "Please confirm.",
                RequestedSchema = new()
            }, cancellationToken);
            return result.Action;
        }
    }
}
