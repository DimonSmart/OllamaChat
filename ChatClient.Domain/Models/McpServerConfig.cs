using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

public class McpServerConfig : IMcpServerDescriptor
{
    public Guid? Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public string? BuiltInKey { get; set; }

    public string? Command { get; set; }
    public string[]? Arguments { get; set; }
    public bool? PassSessionBindingArgument { get; set; }

    [JsonPropertyName("sse")]
    public string? Sse { get; set; }

    // Remote endpoint remains in the legacy Sse field for compatibility.
    public bool UseStreamableHttp { get; set; }
    public string? RegistryServerId { get; set; }
    public Dictionary<string, string> ProtectedHttpHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? SamplingModel { get; set; }

    public List<McpOverrideDefinition> OverrideDefinitions { get; set; } = [];
    IReadOnlyList<McpOverrideDefinition> IMcpServerDescriptor.OverrideDefinitions => OverrideDefinitions;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
