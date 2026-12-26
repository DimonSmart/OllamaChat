using System.IO.Compression;
using System.Net;
using System.Text;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Domain.Models;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatClient.Tests;

public sealed class PortablePluginInstallerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task InstallAndUpdate_PreserveIdentityAndSnapshots_AndDiscoverNativeSkills()
    {
        var root = LocalMarkdownPluginServiceTests.CreateRoot();
        try
        {
            var config = Configuration(root);
            var service = new LocalMarkdownPluginService(config, NullLogger<LocalMarkdownPluginService>.Instance);
            var handler = new ArchiveHandler(Archive("1.0", "original reference"));
            var installer = new GitHubPluginInstaller(new Factory(handler), service, config);
            using var catalog = await installer.DiscoverAsync("https://github.com/acme/plugins/tree/marketplace/portable/example", null, Token);
            Assert.Equal("https://codeload.github.com/acme/plugins/zip/marketplace", handler.LastUri);
            var package = Assert.Single(catalog.Candidates);
            Assert.Equal("portable/example", package.PackagePath);
            Assert.Equal("Example Plugin", package.Plugin.DisplayName);
            Assert.Equal(["review"], package.Plugin.Skills);
            Assert.Contains(package.Plugin.Warnings!, x => x.Contains("Hooks"));
            Assert.Contains(package.Plugin.Warnings!, x => x.Contains("Unknown manifest field"));
            var first = await installer.InstallAsync(catalog, package.PackagePath, Token);
            var second = await installer.InstallAsync(catalog, package.PackagePath, Token);
            Assert.Equal(first.Id, second.Id);
            Assert.Equal(first.Directory, second.Directory);
            Assert.True(File.Exists(Path.Combine(first.Directory, "skills", "review", "assets", "template.txt")));
            var restarted = new LocalMarkdownPluginService(config, NullLogger<LocalMarkdownPluginService>.Instance);
            Assert.Equal(first.Source, Assert.Single(await restarted.GetAllAsync()).Source);

            var profile = new AgentSkillsProfile { PluginIds = [first.Id] };
            var discovery = await AgentSkillsDiscovery.DiscoverAsync(profile, null, NullLogger.Instance, Token, restarted);
            try
            {
                Assert.Equal("review", Assert.Single(discovery.Skills).Name);
                var skill = Assert.IsType<AgentFileSkill>(Assert.Single(await discovery.Source!.GetSkillsAsync(null!, Token)));
                Assert.Contains("references/methodology.md", await skill.GetContentAsync(Token));
                var resource = Assert.IsAssignableFrom<AgentSkillResource>(await skill.GetResourceAsync("references/methodology.md", Token));
                Assert.Equal("original reference", await resource.ReadAsync(null, Token));
                var nested = Assert.IsAssignableFrom<AgentSkillResource>(
                    await skill.GetResourceAsync("assets/bootstrap/.hidden/templates/deep.md", Token));
                Assert.Equal("nested template", await nested.ReadAsync(null, Token));
                Assert.Equal("original reference", File.ReadAllText(Path.Combine(first.Directory, "skills", "review", "references", "methodology.md")));
            }
            finally { discovery.Source?.Dispose(); }

            await restarted.SetEnabledAsync(first.Id, false);
            handler.Content = Archive("2.0", "new reference");
            var updated = await installer.UpdateAsync(first.Id, Token);
            Assert.Equal(first.Id, updated.Id);
            Assert.False(updated.Enabled);
            Assert.NotEqual(first.Directory, updated.Directory);
            Assert.Equal("2.0", service.Inspect(updated).Version);
            Assert.Equal("original reference", File.ReadAllText(Path.Combine(first.Directory, "skills", "review", "references", "methodology.md")));
            Assert.Equal("new reference", File.ReadAllText(Path.Combine(updated.Directory, "skills", "review", "references", "methodology.md")));
            await service.SetEnabledAsync(first.Id, true);
            await service.RemoveAsync(first.Id);
            Assert.Empty(await restarted.GetAllAsync());
            Assert.True(Directory.Exists(updated.Directory));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task InvalidArchiveOrManifest_CannotInstallOrEscape()
    {
        var root = LocalMarkdownPluginServiceTests.CreateRoot();
        try
        {
            var config = Configuration(root);
            var service = new LocalMarkdownPluginService(config, NullLogger<LocalMarkdownPluginService>.Instance);
            var handler = new ArchiveHandler(Archive("1.0", "ref", extraPath: "repo/../../escaped"));
            var installer = new GitHubPluginInstaller(new Factory(handler), service, config);
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.DiscoverAsync("acme/plugins", "main", Token));
            handler.Content = Archive("1.0", "ref", schema: "https://example.com/unknown");
            using var invalid = await installer.DiscoverAsync("acme/plugins", "main", Token);
            Assert.Empty(invalid.Candidates);
            Assert.Empty(await service.GetAllAsync());
            Assert.False(File.Exists(Path.Combine(root, "escaped")));

            handler.Content = Archive("1.0", "ref", extraPath: "repo/portable/example/link", link: true);
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.DiscoverAsync("acme/plugins", "main", Token));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("https://example.com/acme/plugins")]
    [InlineData("http://github.com/acme/plugins")]
    [InlineData("https://github.com@evil.example/acme/plugins")]
    [InlineData("https://github.com/acme/plugins/blob/main/plugin.json")]
    public void ParseSource_RejectsUnsupportedUrls(string url) =>
        Assert.Throws<ArgumentException>(() => GitHubPluginInstaller.ParseSource(url, null));

    [Fact]
    public void ParseSource_SupportsRootAndDirectPackageLinks()
    {
        Assert.Equal(("acme/plugins", "HEAD", (string?)null), GitHubPluginInstaller.ParseSource("acme/plugins", null));
        Assert.Equal(("acme/plugins", "marketplace", (string?)"plugins/example"),
            GitHubPluginInstaller.ParseSource("https://github.com/acme/plugins/tree/marketplace/plugins/example", null));
        Assert.Equal(("acme/plugins", "feature/package", (string?)null), GitHubPluginInstaller.ParseSource("https://github.com/acme/plugins.git", "feature/package"));
    }

    [Theory]
    [InlineData(PortablePluginManifest.Schema)]
    [InlineData(PortablePluginManifest.SchemaV1)]
    public async Task LocalPortableManifest_DiscoversOnlyImmediateSkillDirectories(string schema)
    {
        var root = LocalMarkdownPluginServiceTests.CreateRoot();
        try
        {
            var config = Configuration(root);
            var service = new LocalMarkdownPluginService(config, NullLogger<LocalMarkdownPluginService>.Instance);
            var pluginRoot = Path.Combine(root, "local");
            Directory.CreateDirectory(pluginRoot);
            using (var zip = new MemoryStream(Archive("1.0", "local", schema: schema)))
                PluginPackageFiles.ExtractGitHubArchive(zip, pluginRoot, Token);
            var connected = await service.RegisterAsync(Path.Combine(pluginRoot, "portable", "example"));
            var inspection = service.Inspect(connected);
            Assert.True(inspection.Portable);
            Assert.Equal(schema == PortablePluginManifest.SchemaV1 ? "example" : "Example Plugin", inspection.DisplayName);
            Assert.Equal(["review"], inspection.Skills);
            Assert.Null(inspection.Source);
        }
        finally { Directory.Delete(root, true); }
    }

    public static bool EnableLiveSmoke => Environment.GetEnvironmentVariable("OLLAMACHAT_PORTABLE_PLUGIN_SMOKE") == "1";

    [Fact(Skip = "Set OLLAMACHAT_PORTABLE_PLUGIN_SMOKE=1 to download the public IDD marketplace.", SkipUnless = nameof(EnableLiveSmoke))]
    public async Task PublishedIdd_InstallsRealMarketplacePackagesAndNativeSkills()
    {
        var root = LocalMarkdownPluginServiceTests.CreateRoot();
        try
        {
            var config = Configuration(root);
            var service = new LocalMarkdownPluginService(config, NullLogger<LocalMarkdownPluginService>.Instance);
            var installer = new GitHubPluginInstaller(new LiveFactory(), service, config);
            using var catalog = await installer.DiscoverAsync("DimonSmart/Intent-Driven-Development", "marketplace", Token);
            var intent = catalog.Candidates.Single(x => x.Plugin.Name == "idd-intent");
            var factory = catalog.Candidates.Single(x => x.Plugin.Name == "idd-factory");
            Assert.Equal(intent.Plugin.Version, factory.Plugin.Version);
            var installedIntent = await installer.InstallAsync(catalog, intent.PackagePath, Token);
            var installedFactory = await installer.InstallAsync(catalog, factory.PackagePath, Token);
            var profile = new AgentSkillsProfile { PluginIds = [installedIntent.Id, installedFactory.Id] };
            var discovered = await AgentSkillsDiscovery.DiscoverAsync(profile, null, NullLogger.Instance, Token, service);
            try
            {
                Assert.Equal(intent.Plugin.Skills.Count + factory.Plugin.Skills.Count, discovered.Skills.Count);
                var skills = await discovered.Source!.GetSkillsAsync(null!, Token);
                var help = Assert.IsType<AgentFileSkill>(skills.Single(x => x.Frontmatter.Name == "idd-help"));
                Assert.Contains("references/methodology.md", await help.GetContentAsync(Token));
                var method = Assert.IsAssignableFrom<AgentSkillResource>(await help.GetResourceAsync("references/methodology.md", Token));
                Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<string>(await method.ReadAsync(null, Token))));
                var init = Assert.IsType<AgentFileSkill>(skills.Single(x => x.Frontmatter.Name == "idd-project-init"));
                var template = Assert.IsAssignableFrom<AgentSkillResource>(await init.GetResourceAsync("assets/bootstrap/.idd/intent/INDEX.md", Token));
                Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<string>(await template.ReadAsync(null, Token))));
                Assert.True(File.Exists(Path.Combine(installedIntent.Directory, "skills", "idd-project-init", "assets", "bootstrap", ".idd", "intent", "INDEX.md")));
                Assert.True(File.Exists(Path.Combine(installedFactory.Directory, "skills", "idd-internal-factory-root", "references", "methodology-version.json")));
            }
            finally { discovered.Source?.Dispose(); }
        }
        finally { Directory.Delete(root, true); }
    }

    private static IConfiguration Configuration(string root) => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["LocalMarkdownPlugins:FilePath"] = Path.Combine(root, "registry.json"),
            ["LocalMarkdownPlugins:PackagesDirectory"] = Path.Combine(root, "packages")
        }).Build();

    private static byte[] Archive(string version, string reference, string? extraPath = null, bool link = false,
        string schema = PortablePluginManifest.Schema)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string body, bool symbolicLink = false)
            {
                var entry = zip.CreateEntry(path);
                if (symbolicLink)
                    entry.ExternalAttributes = 0xA000 << 16;
                using var output = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                output.Write(body);
            }
            var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["$schema"] = schema,
                ["name"] = "example",
                ["displayName"] = "Example Plugin",
                ["version"] = version,
                ["future"] = true
            });
            const string prefix = "repo/portable/example/";
            Add(prefix + "plugin.json", json);
            Add(prefix + "hooks.json", "{}");
            Add(prefix + "skills/review/SKILL.md", "---\nname: review\ndescription: Review skill\n---\nRead references/methodology.md.");
            Add(prefix + "skills/review/references/methodology.md", reference);
            Add(prefix + "skills/review/assets/template.txt", "template");
            Add(prefix + "skills/review/assets/bootstrap/.hidden/templates/deep.md", "nested template");
            Add(prefix + "skills/review/nested/deep/SKILL.md", "---\nname: deep\ndescription: Nested skill\n---\nIgnored.");
            if (extraPath is not null)
                Add(extraPath, "data", link);
        }
        return buffer.ToArray();
    }

    private sealed class Factory(ArchiveHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class LiveFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class ArchiveHandler(byte[] content) : HttpMessageHandler
    {
        public byte[] Content { get; set; } = content;
        public string? LastUri { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri!.AbsoluteUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Content) });
        }
    }
}
