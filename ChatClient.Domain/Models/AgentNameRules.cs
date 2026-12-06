namespace ChatClient.Domain.Models;

public static class AgentNameRules
{
    public static bool TryNormalize(string? name, out string normalized)
    {
        var segments = (name ?? string.Empty).Split('/', StringSplitOptions.TrimEntries);
        if (segments.Any(string.IsNullOrEmpty))
        {
            normalized = string.Empty;
            return false;
        }

        normalized = string.Join("/", segments);
        return true;
    }

    public static string Normalize(string? name) =>
        TryNormalize(name, out var normalized)
            ? normalized
            : throw new ArgumentException("Agent name must contain non-empty hierarchy segments.", nameof(name));
}
