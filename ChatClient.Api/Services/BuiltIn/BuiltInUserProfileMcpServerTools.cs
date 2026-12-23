using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;

namespace ChatClient.Api.Services.BuiltIn;

[McpServerToolType]
public sealed class BuiltInUserProfileMcpServerTools
{
    public static IBuiltInMcpServerDescriptor Descriptor { get; } = new BuiltInMcpServerDescriptor(
        id: Guid.Parse("c8c4a3cf-e2d5-4f4d-9a6f-4504e322a2b3"),
        key: "built-in-user-memory",
        name: "User Profile",
        description: "Read and update the explicitly managed user profile. Save only directly stated profile details or explicitly requested changes.",
        toolType: typeof(BuiltInUserProfileMcpServerTools));

    [McpServerTool(Name = "profile_get", ReadOnly = true, UseStructuredContent = true)]
    [Description("Get a stored value from the current user's profile by key.")]
    internal static async Task<object> GetAsync(
        [Description("Profile key.")] string key,
        UserProfileStore store,
        CancellationToken cancellationToken = default)
    {
        var normalizedKey = key?.Trim();
        if (string.IsNullOrEmpty(normalizedKey))
            throw new ArgumentException("User profile key must not be empty.", nameof(key));

        var (exists, value) = await store.GetAsync(normalizedKey, cancellationToken);
        return JsonSerializer.SerializeToElement(new { key = normalizedKey, exists, value });
    }

    [McpServerTool(Name = "profile_get_all", ReadOnly = true, UseStructuredContent = true)]
    [Description("Get all stored values from the current user's profile.")]
    internal static async Task<object> GetAllAsync(
        UserProfileStore store,
        CancellationToken cancellationToken = default) =>
        new { values = await store.GetAllAsync(cancellationToken) };

    [McpServerTool(Name = "profile_set", UseStructuredContent = true)]
    [Description("Set a user profile value when explicitly requested or when the user directly introduces or corrects their own name, preferred language, birth date, birth year or age. An empty or null value deletes the key. Never infer facts or store conversation history, temporary instructions, secrets, or project knowledge.")]
    internal static async Task<object> SetAsync(
        [Description("Profile key.")] string key,
        [Description("String value; empty or null deletes the key.")] string? value,
        UserProfileStore store,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await store.SetAsync(key, value, cancellationToken);
            return JsonSerializer.SerializeToElement(new { key = result.Key, value = result.Value, deleted = result.Deleted });
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("User Profile allows at most ", StringComparison.Ordinal))
        {
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = ex.Message }],
                StructuredContent = JsonSerializer.SerializeToElement(new { code = "ProfileLimitExceeded", message = ex.Message })
            };
        }
    }
}
