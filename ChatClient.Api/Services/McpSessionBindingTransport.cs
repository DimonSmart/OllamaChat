using ChatClient.Domain.Models;
using System.Text;
using System.Text.Json;

namespace ChatClient.Api.Services;

public static class McpSessionBindingTransport
{
    public const string ArgumentName = "--mcp-session-binding";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string[] AppendArguments(string[]? existingArguments, McpServerSessionBinding? binding, bool passSessionBindingArgument = true)
    {
        if (binding is null || !binding.HasIdentity)
        {
            return existingArguments ?? [];
        }

        if (!passSessionBindingArgument)
        {
            if (binding.Roots.Count != 0 || binding.Parameters.Count != 0)
                throw new InvalidOperationException("This server does not accept OllamaChat session binding arguments. Configure access in the external server or explicitly enable the supported extension.");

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
