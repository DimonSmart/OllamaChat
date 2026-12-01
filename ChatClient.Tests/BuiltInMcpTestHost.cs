using ChatClient.Api;
using ChatClient.Api.Services;
using ChatClient.Api.Services.BuiltIn;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Moq;

namespace ChatClient.Tests;

internal sealed class BuiltInMcpTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly AsyncServiceScope _session;
    private readonly IMcpClientService _clients;

    public BuiltInMcpTestHost(Action<IServiceCollection>? configure = null)
    {
        _services = CreateServices(configure);
        _session = _services.CreateAsyncScope();
        _clients = _session.ServiceProvider.GetRequiredService<IMcpClientService>();
    }

    public async Task<McpClient> ConnectAsync(McpServerSessionBinding binding)
    {
        var clients = await _clients.GetMcpClientsAsync(
            new McpClientRequestContext([binding]), TestContext.Current.CancellationToken);
        return Assert.Single(clients).Client;
    }

    public Task DisconnectAsync() => _clients.InvalidateAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await using var services = _services;
        await _session.DisposeAsync();
    }

    public static ServiceProvider CreateServices(Action<IServiceCollection>? configure = null)
    {
        var config = new Mock<IMcpServerConfigService>();
        config.Setup(service => service.GetAllAsync()).ReturnsAsync(BuiltInMcpServerCatalog.Definitions);
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddCliAgentServices()
            .AddSingleton(config.Object);
        configure?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }
}
