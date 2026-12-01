using ChatClient.Domain.Models;
using System.Text;
using System.Text.Json;

namespace ChatClient.Api.Services;

public static class McpSessionBindingTransport
{
    public const string ArgumentName = "--mcp-session-binding";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string[] AppendArguments(string[]? existingArguments, McpServerSessionBinding? binding)
    {
        if (binding is null || !binding.HasIdentity)
        {
            return existingArguments ?? [];
        }

        var arguments = new List<string>(existingArguments ?? []);
        arguments.Add(ArgumentName);
        arguments.Add(Serialize(binding));
        return [.. arguments];
    }

    public static string Serialize(McpServerSessionBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var json = JsonSerializer.Serialize(binding, JsonOptions);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }
}
