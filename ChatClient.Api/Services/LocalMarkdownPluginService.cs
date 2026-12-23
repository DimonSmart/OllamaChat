using System.Text.Json;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Constants;
using ChatClient.Infrastructure.Helpers;
using ChatClient.Infrastructure.Repositories;

namespace ChatClient.Api.Services;

/// <summary>Persistent registry of local and managed Agent Skills plugins.</summary>
public sealed class LocalMarkdownPluginService : ILocalMarkdownPluginService
{
    private readonly JsonFileRepository<List<LocalMarkdownPlugin>> repository;
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public LocalMarkdownPluginService(IConfiguration configuration, ILogger<LocalMarkdownPluginService> logger)
    {
        var path = StoragePathResolver.ResolveUserPath(configuration,
            configuration["LocalMarkdownPlugins:FilePath"], FilePathConstants.DefaultLocalMarkdownPluginsFile);
        repository = new JsonFileRepository<List<LocalMarkdownPlugin>>(path, logger, atomicWrites: true);
    }

    public async Task<IReadOnlyCollection<LocalMarkdownPlugin>> GetAllAsync() =>
        await repository.ReadAsync() ?? [];

    public async Task<LocalMarkdownPlugin> RegisterAsync(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Plugin directory is required.", nameof(directory));
        var fullPath = Path.GetFullPath(directory.Trim().Trim('"'));
        var candidate = new LocalMarkdownPlugin { Directory = fullPath };
        var inspection = Inspect(candidate);
        if (inspection.Diagnostics.Count > 0)
            throw new ArgumentException(string.Join(" ", inspection.Diagnostics), nameof(directory));

        await writeGate.WaitAsync();
        try
        {
            var all = (await repository.ReadAsync() ?? []).ToList();
            if (all.Any(x => string.Equals(x.Directory, fullPath, PathComparison)))
                throw new ArgumentException($"Plugin directory already registered: {fullPath}", nameof(directory));
            all.Add(candidate);
            await repository.WriteAsync(all);
            return candidate;
        }
        finally { writeGate.Release(); }
    }

    public async Task<LocalMarkdownPlugin> RegisterManagedAsync(string directory, ManagedPluginSource source)
    {
        var candidate = new LocalMarkdownPlugin { Directory = Path.GetFullPath(directory), Source = source };
        var inspected = Inspect(candidate);
        if (!inspected.Portable || inspected.Diagnostics.Count > 0 || inspected.Name != source.Name)
            throw new InvalidDataException("Managed installation is not a valid matching portable plugin: " +
                string.Join(" ", inspected.Diagnostics));

        await writeGate.WaitAsync();
        try
        {
            var all = (await repository.ReadAsync() ?? []).ToList();
            var existing = all.FirstOrDefault(x => x.Source is { } remote &&
                StringComparer.OrdinalIgnoreCase.Equals(remote.Repository, source.Repository) &&
                remote.Ref == source.Ref && remote.PackagePath == source.PackagePath);
            if (existing is not null)
            {
                if (existing.Source!.Name != source.Name)
                    throw new InvalidDataException("Package identity changed. Remove the old registration before installing a different plugin.");
                if (existing.Source.ContentHash == source.ContentHash && Directory.Exists(existing.Directory))
                    return existing;
                // Keep old package files so sessions that already loaded them retain their resources.
                existing.Directory = candidate.Directory;
                existing.Source = source;
                await repository.WriteAsync(all);
                return existing;
            }
            all.Add(candidate);
            await repository.WriteAsync(all);
            return candidate;
        }
        finally { writeGate.Release(); }
    }

    public async Task SetEnabledAsync(Guid id, bool enabled)
    {
        await writeGate.WaitAsync();
        try
        {
            var all = (await repository.ReadAsync() ?? []).ToList();
            var plugin = all.FirstOrDefault(x => x.Id == id)
                ?? throw new KeyNotFoundException($"Plugin '{id}' is not registered.");
            plugin.Enabled = enabled;
            await repository.WriteAsync(all);
        }
        finally { writeGate.Release(); }
    }

    public async Task RemoveAsync(Guid id)
    {
        await writeGate.WaitAsync();
        try
        {
            var all = (await repository.ReadAsync() ?? []).ToList();
            if (all.RemoveAll(x => x.Id == id) == 0)
                throw new KeyNotFoundException($"Plugin '{id}' is not registered.");
            await repository.WriteAsync(all);
        }
        finally { writeGate.Release(); }
    }

    public LocalMarkdownPluginInspection Inspect(LocalMarkdownPlugin plugin)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        bool portable = false;
        string? displayName = null;
        var name = string.Empty;
        var version = string.Empty;
        var description = string.Empty;
        string? skillsDirectory = null;
        IReadOnlyList<string> skills = [];

        try
        {
            var root = Path.GetFullPath(plugin.Directory);
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException($"Plugin directory does not exist: {root}");
            portable = File.Exists(Path.Combine(root, "plugin.json"));
            var manifestPath = portable ? Path.Combine(root, "plugin.json")
                : Path.Combine(root, ".codex-plugin", "plugin.json");
            if (!File.Exists(manifestPath))
                throw new FileNotFoundException($"Plugin manifest is missing: {manifestPath}");

            string skillsPath;
            if (portable)
            {
                // Refuse links in package content; native skill resource reads must stay within the package.
                PluginPackageFiles.CheckNoLinks(root);
                (name, version, description, displayName) = PortablePluginManifest.Read(manifestPath, warnings);
                skillsPath = "skills";
                if (File.Exists(Path.Combine(root, "mcp.json")))
                    warnings.Add("MCP servers in this package are not installed.");
                if (File.Exists(Path.Combine(root, "hooks.json")))
                    warnings.Add("Hooks in this package are not executed.");
            }
            else
            {
                using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var manifest = document.RootElement;
                if (manifest.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Plugin manifest must be a JSON object.");
                name = RequiredString(manifest, "name");
                version = RequiredString(manifest, "version");
                description = RequiredString(manifest, "description");
                skillsPath = RequiredString(manifest, "skills");
            }

            if (Path.IsPathRooted(skillsPath))
                throw new InvalidDataException("Plugin skills path must be relative to the plugin directory.");
            var resolved = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, skillsPath)));
            var normalizedRoot = Path.TrimEndingDirectorySeparator(root);
            if (!resolved.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, PathComparison))
                throw new InvalidDataException("Plugin skills path leaves the plugin directory.");
            if (!Directory.Exists(resolved))
                throw new DirectoryNotFoundException($"Plugin skills directory does not exist: {resolved}");

            skillsDirectory = resolved;
            skills = (portable
                    ? Directory.EnumerateDirectories(resolved).Where(d => File.Exists(Path.Combine(d, "SKILL.md")))
                        .Select(Path.GetFileName)
                    : Directory.EnumerateFiles(resolved, "SKILL.md", SearchOption.AllDirectories)
                        .Select(path => Path.GetFileName(Path.GetDirectoryName(path))))
                .Select(x => x!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (skills.Count == 0)
                errors.Add($"No SKILL.md files found in {resolved}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                   or InvalidDataException or ArgumentException)
        {
            errors.Add(ex.Message);
            skillsDirectory = null;
        }

        return new LocalMarkdownPluginInspection(
            plugin.Id, plugin.Directory, plugin.Enabled, name, version, description,
            skillsDirectory, skills, errors, portable, displayName, warnings, plugin.Source);
    }

    private static string RequiredString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidDataException($"Plugin manifest requires a nonempty '{property}' string.");
        return value.GetString()!.Trim();
    }
}
