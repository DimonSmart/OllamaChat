using System.Text.Json;
using System.Text.RegularExpressions;

namespace ChatClient.Api.Services;

/// <summary>Reads Agent Plugins manifests without executing any package components.</summary>
internal static partial class PortablePluginManifest
{
    internal const string Schema = "https://agent-plugins.org/schemas/1.1.0/plugin.schema.json";
    internal const string SchemaV1 = "https://agent-plugins.org/schemas/1.0.0/plugin.schema.json";

    private static readonly HashSet<string> StringFields = new(StringComparer.Ordinal)
    {
        "version", "displayName", "description", "homepage", "repository", "license",
        "privacyPolicyUrl", "termsOfServiceUrl"
    };

    internal static (string Name, string Version, string Description, string DisplayName) Read(
        string path, List<string> warnings)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Agent Plugins manifest must be a JSON object.");
        RequireUniqueProperties(root);
        if (!root.TryGetProperty("$schema", out var schema) || schema.ValueKind != JsonValueKind.String ||
            schema.GetString() is not (Schema or SchemaV1))
            throw new InvalidDataException("Unsupported Agent Plugins schema; supported versions are 1.0.0 and 1.1.0.");
        var isV1 = schema.GetString() == SchemaV1;
        if (!root.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String ||
            !NamePattern().IsMatch(nameElement.GetString()!))
            throw new InvalidDataException("Invalid Agent Plugins name.");

        foreach (var property in root.EnumerateObject())
        {
            if (isV1 && property.Name is ("displayName" or "privacyPolicyUrl" or "termsOfServiceUrl"))
            {
                warnings.Add($"Unknown manifest field '{property.Name}' ignored.");
                continue;
            }
            if (StringFields.Contains(property.Name))
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException($"Manifest '{property.Name}' must be a string.");
            }
            else
                switch (property.Name)
                {
                    case "$schema":
                    case "name":
                        break;
                    case "author":
                        RequireObject(property.Value, "author");
                        foreach (var field in property.Value.EnumerateObject())
                            if (field.Name is not ("name" or "email" or "url") || field.Value.ValueKind != JsonValueKind.String)
                                throw new InvalidDataException("Manifest author contains an invalid field.");
                        break;
                    case "keywords":
                        if (property.Value.ValueKind != JsonValueKind.Array ||
                            property.Value.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))
                            throw new InvalidDataException("Manifest keywords must be an array of strings.");
                        break;
                    case "extensions":
                        RequireObject(property.Value, "extensions");
                        foreach (var extension in property.Value.EnumerateObject())
                        {
                            if (!NamespacePattern().IsMatch(extension.Name) || extension.Value.ValueKind != JsonValueKind.Object)
                                throw new InvalidDataException("Invalid Agent Plugins extension namespace or value.");
                            warnings.Add($"Extension '{extension.Name}' is not interpreted.");
                        }
                        break;
                    default:
                        warnings.Add($"Unknown manifest field '{property.Name}' ignored.");
                        break;
                }
        }

        string Optional(string field) => root.TryGetProperty(field, out var value) ? value.GetString()! : "";
        var name = nameElement.GetString()!;
        return (name, Optional("version"), Optional("description"),
            isV1 || string.IsNullOrWhiteSpace(Optional("displayName")) ? name : Optional("displayName"));
    }

    private static void RequireObject(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"Manifest '{name}' must be an object.");
        RequireUniqueProperties(value);
    }

    private static void RequireUniqueProperties(JsonElement value)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
            if (!seen.Add(field.Name))
                throw new InvalidDataException($"Duplicate manifest field '{field.Name}'.");
    }

    [GeneratedRegex(@"^(?!.*(?:--|\.\.))[a-z0-9](?:[a-z0-9.-]{0,62}[a-z0-9])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex NamespacePattern();
}
