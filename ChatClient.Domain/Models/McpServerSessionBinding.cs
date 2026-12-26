using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

public sealed class McpServerSessionBinding
{
    public static readonly Guid RetiredMarkdownServerId = Guid.Parse("6d2ce2af-b2eb-4c52-b4ef-8df1bbcaf7c2");
    public const string RetiredMarkdownServerKey = "built-in-markdown-document";
    public const string RetiredMarkdownServerName = "Built-in Markdown Document MCP Server";

    [JsonIgnore]
    public bool IsRetiredMarkdownServer => ServerId == RetiredMarkdownServerId ||
        ((ServerId is null || ServerId == Guid.Empty) &&
         (string.Equals(ServerName?.Trim(), RetiredMarkdownServerName, StringComparison.OrdinalIgnoreCase) ||
          string.Equals(ServerName?.Trim(), RetiredMarkdownServerKey, StringComparison.OrdinalIgnoreCase)));

    private static readonly Guid UserProfileServerId = Guid.Parse("c8c4a3cf-e2d5-4f4d-9a6f-4504e322a2b3");
    private const string LegacyUserProfileName = "Built-in User Memory MCP Server";
    private const string UserProfileName = "User Profile";

    private bool IsUserProfile => ServerId == UserProfileServerId ||
        ((ServerId is null || ServerId == Guid.Empty) &&
         (string.Equals(ServerName?.Trim(), LegacyUserProfileName, StringComparison.OrdinalIgnoreCase) ||
          string.Equals(ServerName?.Trim(), UserProfileName, StringComparison.OrdinalIgnoreCase)));

    [JsonIgnore]
    public bool IsToDotServer => ServerId == ToDotAgentDefinitions.McpServerId ||
        ((ServerId is null || ServerId == Guid.Empty) &&
         (string.Equals(ServerName?.Trim(), "Built-in Dot", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(ServerName?.Trim(), "built-in-dot", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(ServerName?.Trim(), ToDotAgentDefinitions.McpServerName, StringComparison.OrdinalIgnoreCase) ||
          string.Equals(ServerName?.Trim(), ToDotAgentDefinitions.McpServerKey, StringComparison.OrdinalIgnoreCase)));

    public string? GetCompatibleServerName() => IsUserProfile ? UserProfileName :
        IsToDotServer ? ToDotAgentDefinitions.McpServerName : ServerName;

    public Guid? BindingId { get; set; }

    public Guid? ServerId { get; set; }

    public string? ServerName { get; set; }

    public string? DisplayName { get; set; }

    public bool Enabled { get; set; } = true;

    public bool SelectAllTools { get; set; } = true;

    public List<string> SelectedTools { get; set; } = [];

    public List<string> Roots { get; set; } = [];

    public Dictionary<string, string?> Parameters { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool HasIdentity =>
        (ServerId is Guid serverId && serverId != Guid.Empty) ||
        !string.IsNullOrWhiteSpace(ServerName);

    [JsonIgnore]
    public bool HasBindingIdentity => BindingId is Guid bindingId && bindingId != Guid.Empty;

    public string GetIdentityKey()
    {
        if (IsUserProfile)
            return $"id:{UserProfileServerId:D}";
        if (IsToDotServer)
            return $"id:{ToDotAgentDefinitions.McpServerId:D}";

        if (ServerId is Guid serverId && serverId != Guid.Empty)
        {
            return $"id:{serverId:D}";
        }

        var serverName = ServerName?.Trim();
        if (!string.IsNullOrWhiteSpace(serverName))
        {
            return $"name:{serverName}";
        }

        return string.Empty;
    }

    public string GetBindingKey()
    {
        if (BindingId is Guid bindingId && bindingId != Guid.Empty)
        {
            return $"binding:{bindingId:N}";
        }

        return GetIdentityKey();
    }

    public bool Matches(IMcpServerDescriptor serverDescriptor)
    {
        ArgumentNullException.ThrowIfNull(serverDescriptor);

        if (IsRetiredMarkdownServer)
            return false;

        if (ServerId is Guid serverId &&
            serverId != Guid.Empty &&
            serverDescriptor.Id is Guid descriptorId &&
            descriptorId == serverId)
        {
            return true;
        }

        if (IsUserProfile)
            return serverDescriptor.Id == UserProfileServerId;
        if (IsToDotServer)
            return serverDescriptor.Id == ToDotAgentDefinitions.McpServerId;

        if (!string.IsNullOrWhiteSpace(ServerName))
        {
            var bindingServerName = ServerName.Trim();
            return string.Equals(bindingServerName, serverDescriptor.Name, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(bindingServerName, GetShortServerName(serverDescriptor.Name), StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string GetShortServerName(string? serverName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
        {
            return string.Empty;
        }

        var trimmed = serverName.Trim();
        var separatorIndex = trimmed.LastIndexOf('.');
        return separatorIndex >= 0 && separatorIndex < trimmed.Length - 1
            ? trimmed[(separatorIndex + 1)..]
            : trimmed;
    }


    // The old delete-only and free-text memory permissions cannot be mapped safely
    // to profile_set: that would grant broader write access than the user selected.
    public IReadOnlyList<string> GetCompatibleSelectedTools()
    {
        if (IsToDotServer)
            return SelectedTools.Select(ToDotAgentDefinitions.CurrentToolName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        if (!IsUserProfile)
        {
            return SelectedTools;
        }

        return SelectedTools.Select(static name => name.Trim().ToLowerInvariant() switch
            {
                "prefs_get" => "profile_get",
                "prefs_get_all" => "profile_get_all",
                "prefs_set" => "profile_set",
                "profile_get" => "profile_get",
                "profile_get_all" => "profile_get_all",
                "profile_set" => "profile_set",
                _ => null
            })
            .Where(static name => name is not null)
            .Select(static name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public McpServerSessionBinding Clone()
    {
        return new McpServerSessionBinding
        {
            BindingId = BindingId,
            ServerId = IsUserProfile ? UserProfileServerId : IsToDotServer ? ToDotAgentDefinitions.McpServerId : ServerId,
            ServerName = GetCompatibleServerName(),
            DisplayName = IsUserProfile && string.Equals(DisplayName?.Trim(), LegacyUserProfileName, StringComparison.OrdinalIgnoreCase)
                ? UserProfileName : IsToDotServer && string.Equals(DisplayName?.Trim(), "Built-in Dot", StringComparison.OrdinalIgnoreCase)
                    ? ToDotAgentDefinitions.McpServerName : DisplayName,
            Enabled = Enabled,
            SelectAllTools = SelectAllTools,
            SelectedTools = [.. GetCompatibleSelectedTools()],
            Roots = [.. Roots],
            Parameters = new Dictionary<string, string?>(Parameters, StringComparer.OrdinalIgnoreCase)
        };
    }
}
