using System.Text.RegularExpressions;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Helpers;

namespace ChatClient.Api.Services;

/// <summary>Downloads public GitHub repositories as data and installs selected portable plugin packages.
/// No Git executable, package scripts, hooks or MCP servers are launched.</summary>
public sealed partial class GitHubPluginInstaller(
    IHttpClientFactory clients,
    ILocalMarkdownPluginService registry,
    IConfiguration configuration)
{
    private const long MaximumDownloadBytes = 256L * 1024 * 1024;
    private readonly string packagesRoot = StoragePathResolver.ResolveUserPath(configuration,
        configuration["LocalMarkdownPlugins:PackagesDirectory"], "UserData/plugin-packages");

    public sealed record Candidate(string PackagePath, LocalMarkdownPluginInspection Plugin);

    public sealed class Catalog : IDisposable
    {
        internal Catalog(string directory, string repository, string gitRef, IReadOnlyList<Candidate> candidates, IReadOnlyList<string> diagnostics)
        {
            Directory = directory;
            Repository = repository;
            Ref = gitRef;
            Candidates = candidates;
            Diagnostics = diagnostics;
        }

        internal string Directory { get; }
        public string Repository { get; }
        public string Ref { get; }
        public IReadOnlyList<Candidate> Candidates { get; }
        public IReadOnlyList<string> Diagnostics { get; }

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Directory))
                System.IO.Directory.Delete(Directory, true);
        }
    }

    public async Task<Catalog> DiscoverAsync(string repository, string? gitRef = null,
        CancellationToken cancellationToken = default)
    {
        var source = ParseSource(repository, gitRef);
        var staging = Path.Combine(packagesRoot, ".staging", Guid.NewGuid().ToString("N"));
        var content = Path.Combine(staging, "repository");
        var archive = Path.Combine(staging, "repo.zip");
        Directory.CreateDirectory(content);
        try
        {
            var url = $"https://codeload.github.com/{source.Repository}/zip/{Uri.EscapeDataString(source.Ref)}";
            using var client = clients.CreateClient();
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaximumDownloadBytes)
                throw new InvalidDataException("Repository archive exceeds the download size limit.");
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = File.Open(archive, FileMode.CreateNew))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    if ((total += read) > MaximumDownloadBytes)
                        throw new InvalidDataException("Repository archive exceeds the download size limit.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }
            await using (var input = File.OpenRead(archive))
                PluginPackageFiles.ExtractGitHubArchive(input, content, cancellationToken);
            File.Delete(archive);

            var candidates = new List<Candidate>();
            var diagnostics = new List<string>();
            foreach (var manifest in Directory.EnumerateFiles(content, "plugin.json", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = Path.GetDirectoryName(manifest)!;
                var relative = Path.GetRelativePath(content, directory).Replace('\\', '/');
                if (relative.Split('/').Any(part => part.StartsWith('.') && part != "."))
                    continue;
                if (source.Path is not null && relative != source.Path)
                    continue;
                var inspection = registry.Inspect(new LocalMarkdownPlugin { Directory = directory });
                // Codex-only manifests and unrelated plugin.json files are not portable candidates.
                if (inspection.Portable && inspection.Diagnostics.Count == 0)
                    candidates.Add(new(relative, inspection));
                else if (inspection.Portable)
                    diagnostics.Add($"{relative}: {string.Join(" ", inspection.Diagnostics)}");
            }

            return new(staging, source.Repository, source.Ref,
                candidates.OrderBy(c => c.Plugin.Name, StringComparer.Ordinal).ThenBy(c => c.PackagePath).ToArray(), diagnostics);
        }
        catch
        {
            Directory.Delete(staging, true);
            throw;
        }
    }

    public async Task<LocalMarkdownPlugin> InstallAsync(Catalog catalog, string packagePath,
        CancellationToken cancellationToken = default)
    {
        var selected = catalog.Candidates.SingleOrDefault(x => x.PackagePath == packagePath)
            ?? throw new InvalidOperationException("Select a package from the inspected catalog.");
        var repositoryRoot = Path.Combine(catalog.Directory, "repository");
        var source = Path.Combine(repositoryRoot, selected.PackagePath);
        var installed = Path.Combine(packagesRoot, "installed", Guid.NewGuid().ToString("N"));
        try
        {
            var hash = PluginPackageFiles.CopyAndHash(source, installed, cancellationToken);
            var result = await registry.RegisterManagedAsync(installed, new(
                catalog.Repository, catalog.Ref, selected.PackagePath, selected.Plugin.Name, hash));
            if (result.Directory != installed)
                Directory.Delete(installed, true);
            return result;
        }
        catch
        {
            if (Directory.Exists(installed))
                Directory.Delete(installed, true);
            throw;
        }
    }

    public async Task<LocalMarkdownPlugin> UpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var current = (await registry.GetAllAsync()).FirstOrDefault(x => x.Id == id && x.Source is not null)
            ?? throw new InvalidOperationException("Only managed GitHub plugins can be updated.");
        var source = current.Source!;
        using var catalog = await DiscoverAsync(source.Repository, source.Ref, cancellationToken);
        var selected = catalog.Candidates.SingleOrDefault(x => x.PackagePath == source.PackagePath)
            ?? throw new InvalidOperationException("The selected package was not found or is no longer valid.");
        if (selected.Plugin.Name != source.Name)
            throw new InvalidOperationException("Plugin identity changed; review and install explicitly.");
        return await InstallAsync(catalog, selected.PackagePath, cancellationToken);
    }

    internal static (string Repository, string Ref, string? Path) ParseSource(string repository, string? gitRef)
    {
        var input = repository.Trim();
        string? path = null;
        string? urlRef = null;
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme != "https" || uri.Host != "github.com" || !uri.IsDefaultPort ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new ArgumentException("Use a public HTTPS GitHub repository or package tree link.");
            var segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments.Length != 2 && (segments.Length < 4 || segments[2] != "tree"))
                throw new ArgumentException("Use a GitHub repository or tree URL.");
            input = $"{segments[0]}/{segments[1]}";
            if (segments.Length >= 4)
            {
                urlRef = Uri.UnescapeDataString(segments[3]);
                if (segments.Length > 4)
                    path = string.Join('/', segments.Skip(4).Select(Uri.UnescapeDataString));
                if (path?.Split('/').Any(p => p is "." or ".." || p.Contains('\\') || p.Contains(':')) == true)
                    throw new ArgumentException("Invalid package path.");
            }
        }

        if (input.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            input = input[..^4];
        if (!RepositoryPattern().IsMatch(input) || input.Split('/').Any(p => p is "." or ".."))
            throw new ArgumentException("Enter a GitHub repository as owner/name or its HTTPS URL.");
        var reference = string.IsNullOrWhiteSpace(gitRef) ? urlRef ?? "HEAD" : gitRef.Trim();
        if (urlRef is not null && urlRef != reference)
            throw new ArgumentException("The URL and Git ref specify different revisions.");
        if (!RefPattern().IsMatch(reference) || reference.Split('/').Any(p => p is "." or ".." || p.Length == 0))
            throw new ArgumentException("Invalid Git ref.");
        return (input, reference, path);
    }

    [GeneratedRegex(@"^[a-zA-Z0-9-]+/[a-zA-Z0-9_.-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex(@"^[a-zA-Z0-9_.\-/]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex RefPattern();
}
