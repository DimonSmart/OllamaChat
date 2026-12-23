using System.Globalization;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public sealed class McpBindingEditorState(IAppToolCatalog catalog) : IDisposable
{
    public sealed class Row(IMcpServerDescriptor? server, McpServerSessionBinding binding)
    {
        public IMcpServerDescriptor? Server { get; } = server;
        public McpServerSessionBinding Binding { get; } = binding;
        public Guid DiscoveryId { get; } = binding.HasBindingIdentity ? binding.BindingId!.Value : Guid.NewGuid();
        public bool Expanded { get; set; }
        public IReadOnlyList<AppToolDescriptor>? Tools { get; internal set; }
        public string? Error { get; internal set; }
        public bool Loading { get; internal set; }
        internal string? CacheKey { get; set; }
        internal long Generation { get; set; }
        internal CancellationTokenSource? PendingDiscovery { get; set; }
        internal bool Persisted { get; set; }

        public string Name => string.IsNullOrWhiteSpace(Binding.DisplayName)
            ? Server?.Name ?? Binding.ServerName ?? "Unavailable server"
            : Binding.DisplayName.Trim();
    }

    private List<McpServerSessionBinding> _bindings = [];
    private IReadOnlyList<IMcpServerDescriptor> _servers = [];
    public List<Row> Rows { get; } = [];

    public void Synchronize(List<McpServerSessionBinding> bindings, IReadOnlyList<IMcpServerDescriptor> servers)
    {
        if (!ReferenceEquals(_bindings, bindings))
        {
            foreach (var row in Rows)
                Invalidate(row);
            Rows.Clear();
            _bindings = bindings;
        }
        if (!ReferenceEquals(_servers, servers))
        {
            foreach (var row in Rows)
                Invalidate(row);
            Rows.Clear();
            _servers = servers;
        }

        foreach (var row in Rows.ToArray())
        {
            if (_bindings.Contains(row.Binding))
            {
                row.Persisted = true;
                continue;
            }
            if (!row.Persisted && row.Server is not null && !_bindings.Any(b => ReferenceEquals(Resolve(b), row.Server)))
                continue;
            Invalidate(row);
            Rows.Remove(row);
        }
        foreach (var binding in _bindings)
        {
            if (!Rows.Any(row => ReferenceEquals(row.Binding, binding)))
                Rows.Add(new Row(Resolve(binding), binding) { Persisted = true });
        }
        foreach (var server in servers)
        {
            if (!Rows.Any(row => ReferenceEquals(row.Server, server)))
                Rows.Add(new Row(server, NewBinding(server)));
        }
    }

    private IMcpServerDescriptor? Resolve(McpServerSessionBinding binding) =>
        binding.IsRetiredMarkdownServer ? null :
        binding.ServerId is Guid id && id != Guid.Empty
            ? _servers.FirstOrDefault(server => server.Id == id)
            : _servers.FirstOrDefault(binding.Matches);

    private static McpServerSessionBinding NewBinding(IMcpServerDescriptor server) => new()
    {
        BindingId = Guid.NewGuid(),
        ServerId = server.Id,
        ServerName = server.Name,
        Enabled = false,
        SelectAllTools = true
    };

    public bool IsPersisted(Row row) => _bindings.Contains(row.Binding);

    public void Persist(Row row)
    {
        if (!row.Binding.HasBindingIdentity)
            row.Binding.BindingId = row.DiscoveryId;
        if (row.Server is not null)
        {
            row.Binding.ServerId = row.Server.Id;
            row.Binding.ServerName = row.Server.Name;
        }
        if (!IsPersisted(row))
            _bindings.Add(row.Binding);
        row.Persisted = true;
    }

    public Row AddBinding(Row row)
    {
        var server = row.Server ?? throw new InvalidOperationException("Server is not registered.");
        if (!IsPersisted(row))
        {
            Persist(row);
            return row;
        }
        var added = new Row(server, NewBinding(server));
        Rows.Add(added);
        Persist(added);
        return added;
    }

    public void Remove(Row row)
    {
        _bindings.Remove(row.Binding);
        Invalidate(row);
        Rows.Remove(row);
        Synchronize(_bindings, _servers);
    }

    public static bool IsActive(McpServerSessionBinding binding) =>
        binding.Enabled && binding.HasIdentity &&
        (binding.SelectAllTools || binding.GetCompatibleSelectedTools().Count > 0);

    // A server checkbox enables/disables its configured scope. An explicit
    // allow-list is retained on disable; re-enabling never silently broadens it.
    public void SetServerEnabled(Row row, bool enabled)
    {
        if (row.Server is null || IsActive(row.Binding) == enabled)
            return;
        var binding = row.Binding;
        if (enabled && !binding.SelectAllTools && binding.GetCompatibleSelectedTools().Count == 0)
        {
            // First-time enable (or a previous deselection of the last tool).
            binding.SelectAllTools = true;
            binding.SelectedTools.Clear();
        }
        binding.Enabled = enabled;
        Persist(row);
    }

    // Only the explicit scope control grants future tools.
    public void AllowAllTools(Row row)
    {
        if (row.Server is null)
            return;
        row.Binding.Enabled = true;
        row.Binding.SelectAllTools = true;
        row.Binding.SelectedTools.Clear();
        Persist(row);
    }

    public static bool IsToolSelected(McpServerSessionBinding binding, string name) =>
        IsActive(binding) && (binding.SelectAllTools ||
            binding.GetCompatibleSelectedTools().Contains(name, StringComparer.OrdinalIgnoreCase));

    public void ToggleTool(Row row, string name, bool selected)
    {
        var binding = row.Binding;
        if (!IsActive(binding))
        {
            if (!selected)
                return;
            binding.SelectAllTools = false;
            binding.SelectedTools = [];
        }
        else if (binding.SelectAllTools)
        {
            if (selected || row.Tools is null)
                return;
            binding.SelectAllTools = false;
            binding.SelectedTools = row.Tools.Select(tool => tool.ToolName)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        else
            binding.SelectedTools = binding.GetCompatibleSelectedTools().ToList();

        if (selected && !binding.SelectedTools.Contains(name, StringComparer.OrdinalIgnoreCase))
            binding.SelectedTools.Add(name);
        if (!selected)
            binding.SelectedTools.RemoveAll(tool => string.Equals(tool, name, StringComparison.OrdinalIgnoreCase));
        binding.Enabled = binding.SelectedTools.Count > 0;
        Persist(row);
    }

    public static string? ConfigurationError(Row row) =>
        row.Binding.IsRetiredMarkdownServer ? "Built-in Markdown Document MCP Server was removed. Configure an external MCP server and select its tools explicitly." :
        row.Server is null ? "Server is no longer registered." :
            GetParameterError(row.Binding, row.Server);

    public static string? GetParameterError(McpServerSessionBinding binding, IMcpServerDescriptor server)
    {
        if (server is McpServerConfig { PassSessionBindingArgument: false } config &&
            !string.IsNullOrWhiteSpace(config.Command) &&
            (binding.Roots.Count != 0 || binding.Parameters.Count != 0))
            return "This server does not accept session binding arguments. Configure access in the external server.";

        foreach (var definition in server.OverrideDefinitions)
        {
            binding.Parameters.TryGetValue(definition.Key, out var value);
            var label = string.IsNullOrWhiteSpace(definition.Label) ? definition.Key : definition.Label;
            if (string.IsNullOrWhiteSpace(value))
            {
                if (definition.Required)
                    return $"Required override: {label}.";
                continue;
            }
            if (definition.GetNormalizedKind() == "int" &&
                !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                return $"Invalid integer override: {label}.";
            if (definition.GetNormalizedKind() == "bool" && !bool.TryParse(value, out _))
                return $"Invalid boolean override: {label}.";
        }
        return null;
    }

    public static bool MatchesName(Row row, string query) =>
        Contains(row.Name, query) || Contains(row.Server?.Name, query) || Contains(row.Binding.ServerName, query);

    public static bool MatchesTool(AppToolDescriptor tool, string query) =>
        Contains(tool.ToolName, query) || Contains(tool.DisplayName, query) || Contains(tool.Description, query);

    private static bool Contains(string? value, string query) =>
        value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

    public static IReadOnlyList<string> GetUnavailableSelectedTools(Row row)
    {
        if (row.Tools is null || !IsActive(row.Binding) || row.Binding.SelectAllTools)
            return [];
        var known = row.Tools.Select(tool => tool.ToolName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return row.Binding.GetCompatibleSelectedTools().Where(name => !known.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool HasToolMatch(Row row, string query) =>
        row.Tools?.Any(tool => MatchesTool(tool, query)) == true ||
        GetUnavailableSelectedTools(row).Any(name => Contains(name, query));

    public static bool IsVisible(Row row, string query, bool enabledOnly) =>
        (!enabledOnly || IsActive(row.Binding)) &&
        (string.IsNullOrWhiteSpace(query) || MatchesName(row, query) ||
            HasToolMatch(row, query));

    public void Dispose()
    {
        foreach (var row in Rows)
            Invalidate(row);
        Rows.Clear();
    }

    public void Invalidate(Row row)
    {
        row.Generation++;
        row.PendingDiscovery?.Cancel();
        row.PendingDiscovery = null;
        row.CacheKey = null;
        row.Tools = null;
        row.Error = null;
        row.Loading = false;
    }

    public async Task DiscoverAsync(Row row, bool retry = false)
    {
        if (!Rows.Contains(row) || ConfigurationError(row) is not null)
            return;
        // Discover the full catalog independently of the user's enabled/allow-list state.
        var request = row.Binding.Clone();
        request.BindingId = row.DiscoveryId;
        request.ServerId = row.Server!.Id;
        request.ServerName = row.Server.Name;
        request.Enabled = true;
        request.SelectAllTools = true;
        request.SelectedTools.Clear();
        var context = new McpClientRequestContext([request], strictDiscovery: true);
        var key = context.BuildFingerprint();
        if (!retry && (row.Loading || row.Tools is not null || row.Error is not null) && row.CacheKey == key)
            return;

        Invalidate(row);
        row.CacheKey = key;
        var generation = row.Generation;
        row.Loading = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        row.PendingDiscovery = timeout;
        try
        {
            var tools = await catalog.ListToolsAsync(context, timeout.Token);
            if (row.Generation != generation || !Rows.Contains(row))
                return;
            row.Tools = tools.Where(tool => tool.BindingId == row.DiscoveryId)
                .OrderBy(tool => tool.ToolName, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception)
        {
            if (row.Generation != generation || !Rows.Contains(row))
                return;
            // Do not surface transport arguments or credentials from exception messages.
            row.Error = timeout.IsCancellationRequested ? "Tool discovery timed out." : "Tool discovery failed.";
        }
        finally
        {
            if (row.Generation == generation)
            {
                row.Loading = false;
                row.PendingDiscovery = null;
            }
        }
    }
}
