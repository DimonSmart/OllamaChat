using ChatClient.Domain.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;

namespace ChatClient.Api.Services;

/// <summary>Remote credentials are protected at rest and scoped to the endpoint, not the agent.</summary>
public sealed class McpRemoteTransportFactory(IDataProtectionProvider protection)
{
    private readonly Func<HttpClient> createClient = () => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

    internal McpRemoteTransportFactory(IDataProtectionProvider protection, Func<HttpClient> createClient) : this(protection) =>
        this.createClient = createClient;

    internal static Uri ValidateEndpoint(string? endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment) || uri.IsLoopback ||
            uri.HostNameType != UriHostNameType.Dns || !uri.IdnHost.Contains('.') ||
            uri.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Registry connections require a concrete public HTTPS endpoint.");
        return uri;
    }

    private IDataProtector ForEndpoint(string endpoint) =>
        protection.CreateProtector("OllamaChat.Mcp.RemoteHeaders.v1", endpoint);

    internal void SetHeader(McpServerConfig config, string name, string value)
    {
        ValidateEndpoint(config.Sse);
        if (!IsAllowedHeader(name) || value.Length > 8192 ||
            value.Any(c => c < 32 || c == 127))
            throw new InvalidOperationException("Invalid remote authentication header.");
        config.ProtectedHttpHeaders[name] = ForEndpoint(config.Sse!).Protect(value);
    }

    internal static bool IsAllowedHeader(string name) =>
        name.Length is > 0 and <= 128 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') &&
        !new[] { "Host", "Content-Length", "Transfer-Encoding", "Connection", "Cookie", "Content-Type", "Accept", "Proxy-Authorization", "Mcp-Session-Id", "Mcp-Protocol-Version" }
            .Contains(name, StringComparer.OrdinalIgnoreCase);

    // Registry connections do not follow redirects: no credential may be sent to a different host.
    public HttpClientTransport Create(McpServerConfig config)
    {
        var endpoint = config.RegistryServerId is not null || config.ProtectedHttpHeaders.Count > 0
            ? ValidateEndpoint(config.Sse)
            : new Uri(config.Sse!);
        var client = createClient();
        try
        {
            foreach (var (name, encrypted) in config.ProtectedHttpHeaders)
            {
                if (!IsAllowedHeader(name) ||
                    !client.DefaultRequestHeaders.TryAddWithoutValidation(name, ForEndpoint(config.Sse!).Unprotect(encrypted)))
                    throw new InvalidOperationException("Could not configure remote authentication.");
            }
            return new HttpClientTransport(new HttpClientTransportOptions
            {
                Name = config.Name,
                Endpoint = endpoint,
                TransportMode = HttpTransportMode.StreamableHttp
            }, client, NullLoggerFactory.Instance, ownsHttpClient: true);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal async Task<string[]> ProbeAsync(McpServerConfig config, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var transport = Create(config);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        return (await client.ListToolsAsync(cancellationToken: timeout.Token))
            .Select(t => t.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToArray();
    }
}
