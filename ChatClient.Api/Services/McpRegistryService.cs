using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ChatClient.Api.Services;

public sealed record RegistryMcpCandidate(string Id, string Title, string Description, string Version,
    string? PublisherUrl, bool SupportsRemote);
internal sealed record RegistryMcpHeader(string Name, string Description, bool Secret, bool Required, string? Value);
internal sealed record RegistryMcpRemote(RegistryMcpCandidate Candidate, string Endpoint, IReadOnlyList<RegistryMcpHeader> Headers);

/// <summary>Consumes the standard Registry metadata; does not execute registry-supplied commands.</summary>
public sealed class McpRegistryService : IDisposable
{
    internal const string RegistryBase = "https://registry.modelcontextprotocol.io/v0.1/";
    private readonly HttpClient http;
    public McpRegistryService() : this(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    { BaseAddress = new Uri(RegistryBase), Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 })
    { }
    internal McpRegistryService(HttpClient http) => this.http = http;
    public void Dispose() => http.Dispose();

    public async Task<IReadOnlyList<RegistryMcpCandidate>> SearchAsync(string query, CancellationToken token)
    {
        query = query.Trim();
        if (query.Length is < 2 or > 160)
            throw new ArgumentException("Enter a server name (2–160 characters).");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var candidates = new Dictionary<string, RegistryMcpCandidate>(StringComparer.OrdinalIgnoreCase);
        // Searching "github" alone also matches every io.github.* namespace. Search server suffix first.
        var normalized = Regex.Replace(query.ToLowerInvariant(), @"\s+", "-");
        foreach (var term in (query.Contains('/') ? new[] { query } : new[] { "/" + normalized, normalized, query }).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string? cursor = null;
            for (int page = 0; page < 3; page++)
            {
                var path = "servers?version=latest&limit=100&search=" + Uri.EscapeDataString(term);
                if (cursor is not null)
                    path += "&cursor=" + Uri.EscapeDataString(cursor);
                using var doc = await GetAsync(path, timeout.Token);
                if (!doc.RootElement.TryGetProperty("servers", out var results))
                    break;
                foreach (var result in results.EnumerateArray())
                {
                    if (!IsActive(result) || !result.TryGetProperty("server", out var server))
                        continue;
                    var candidate = ParseCandidate(server);
                    if (candidate.Id.Length != 0)
                        candidates[candidate.Id] = candidate;
                }
                cursor = doc.RootElement.TryGetProperty("metadata", out var metadata) ? Read(metadata, "nextCursor") : null;
                if (string.IsNullOrWhiteSpace(cursor) || candidates.Values.Any(c => Score(c, query) >= 100))
                    break;
            }
            if (candidates.Values.Any(c => Score(c, query) >= 100))
                break;
        }
        return candidates.Values.OrderByDescending(c => Score(c, query))
            .ThenByDescending(c => c.SupportsRemote).ThenBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Take(12).ToArray();
    }

    internal async Task<RegistryMcpRemote> ResolveAsync(string serverId, CancellationToken token)
    {
        if (serverId.Length > 220 || !Regex.IsMatch(serverId, @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$"))
            throw new ArgumentException("Use an exact registry ID returned by search_mcp_servers.");
        using var doc = await GetAsync("servers/" + Uri.EscapeDataString(serverId) + "/versions/latest", token);
        if (!IsActive(doc.RootElement))
            throw new InvalidOperationException("Registry entry is no longer active.");
        var server = doc.RootElement.GetProperty("server");
        var candidate = ParseCandidate(server);
        if (!string.Equals(candidate.Id, serverId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Registry ID does not match the requested server.");
        if (!server.TryGetProperty("remotes", out var remotes))
            throw new InvalidOperationException("This server requires local installation, which is not supported yet.");
        foreach (var remote in remotes.EnumerateArray())
        {
            if (Read(remote, "type") != "streamable-http")
                continue;
            var url = Read(remote, "url") ?? "";
            if (url.Contains('{') || url.Contains('}'))
                continue;
            McpRemoteTransportFactory.ValidateEndpoint(url);
            var headers = new List<RegistryMcpHeader>();
            if (remote.TryGetProperty("headers", out var values))
                foreach (var item in values.EnumerateArray())
                {
                    var name = Read(item, "name") ?? "";
                    if (!McpRemoteTransportFactory.IsAllowedHeader(name))
                        throw new InvalidOperationException("Registry entry requires an unsupported HTTP header.");
                    var value = Flag(item, "isSecret") ? null : Read(item, "value") ?? Read(item, "default");
                    if (value?.Contains('{') == true)
                        value = null;
                    headers.Add(new(name, Limit(Read(item, "description"), 300), Flag(item, "isSecret"),
                        Flag(item, "isRequired"), value));
                }
            return new(candidate, url, headers.DistinctBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToArray());
        }
        throw new InvalidOperationException("No concrete Streamable HTTP endpoint is available.");
    }

    private async Task<JsonDocument> GetAsync(string path, CancellationToken token)
    {
        using var response = await http.GetAsync(new Uri(new Uri(RegistryBase), path), token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Server was not found in the registry.");
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
    }

    private static RegistryMcpCandidate ParseCandidate(JsonElement server)
    {
        var id = Read(server, "name") ?? "";
        var title = Limit(Read(server, "title") ?? id, 100);
        var hasRemote = server.TryGetProperty("remotes", out var remotes) &&
            remotes.EnumerateArray().Any(r => Read(r, "type") == "streamable-http");
        return new(id, title, Limit(Read(server, "description"), 400), Limit(Read(server, "version"), 80),
            server.TryGetProperty("repository", out var repository) ? Limit(Read(repository, "url"), 250) : Limit(Read(server, "websiteUrl"), 250),
            hasRemote);
    }

    private static bool IsActive(JsonElement result) =>
        !result.TryGetProperty("_meta", out var meta) ||
        !meta.TryGetProperty("io.modelcontextprotocol.registry/official", out var official) ||
        Read(official, "status") is null or "active";

    private static int Score(RegistryMcpCandidate c, string query)
    {
        var suffix = c.Id.Split('/').Last();
        if (c.Id.Equals(query, StringComparison.OrdinalIgnoreCase))
            return 200;
        if (c.Title.Equals(query, StringComparison.OrdinalIgnoreCase))
            return 150;
        var normalized = Regex.Replace(query, @"\s+", "-");
        if (suffix.Equals(normalized, StringComparison.OrdinalIgnoreCase) || suffix.Equals(normalized + "-mcp-server", StringComparison.OrdinalIgnoreCase) || suffix.Equals(normalized + "-mcp", StringComparison.OrdinalIgnoreCase))
            return 100;
        if (suffix.StartsWith(normalized, StringComparison.OrdinalIgnoreCase))
            return 75;
        if (suffix.Contains(normalized, StringComparison.OrdinalIgnoreCase))
            return 50;
        return c.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ? 25 : 0;
    }

    private static string? Read(JsonElement e, string key) =>
        e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static bool Flag(JsonElement e, string key) =>
        e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.True;
    private static string Limit(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];
}
