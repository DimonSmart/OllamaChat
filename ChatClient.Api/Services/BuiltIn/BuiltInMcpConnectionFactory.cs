using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Domain.Models;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.IO.Pipelines;

namespace ChatClient.Api.Services.BuiltIn;

public sealed class BuiltInMcpConnectionFactory(IServiceScopeFactory scopeFactory, ILoggerFactory loggerFactory)
{
    internal async Task<McpClientHandle> ConnectAsync(
        IBuiltInMcpServerDescriptor definition,
        McpServerSessionBinding? binding,
        McpClientOptions clientOptions,
        Guid? callerChatId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scope = scopeFactory.CreateAsyncScope();
        ServerConnection? connection = null;
        try
        {
            var services = scope.ServiceProvider;
            services.GetRequiredService<McpServerSessionContext>().SetBinding(binding);
            services.GetRequiredService<ChatSessionIdentity>().Id = callerChatId;
            var options = new McpServerOptions
            {
                ServerInfo = new Implementation { Name = definition.Name, Version = "1.0.0" },
                ToolCollection = definition.CreateTools(services),
                // Bindings and cursor state belong to the connection scope.
                ScopeRequests = false
            };

            var clientToServer = new Pipe();
            var serverToClient = new Pipe();
            var transport = new StreamServerTransport(
                clientToServer.Reader.AsStream(),
                serverToClient.Writer.AsStream(),
                definition.Name,
                loggerFactory);
            try
            {
                var server = McpServer.Create(transport, options, loggerFactory, services);
                connection = new ServerConnection(server, server.RunAsync(), scope);
            }
            catch
            {
                await transport.DisposeAsync();
                throw;
            }

            // The SDK takes ownership of the client streams when it connects.
            var serverInput = clientToServer.Writer.AsStream();
            var serverOutput = serverToClient.Reader.AsStream();
            try
            {
                var client = await McpClient.CreateAsync(
                    new StreamClientTransport(serverInput, serverOutput, loggerFactory),
                    clientOptions,
                    loggerFactory,
                    cancellationToken);
                return new McpClientHandle(client, definition, binding?.Clone()) { ServerConnection = connection };
            }
            catch
            {
                await serverInput.DisposeAsync();
                await serverOutput.DisposeAsync();
                throw;
            }
        }
        catch
        {
            if (connection is not null)
                await connection.DisposeAsync();
            else
                await scope.DisposeAsync();

            throw;
        }
    }

    private sealed class ServerConnection(McpServer server, Task serverRun, AsyncServiceScope scope) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using var ownedScope = scope;
            try
            {
                await server.DisposeAsync();
            }
            finally
            {
                await serverRun;
            }
        }
    }
}
