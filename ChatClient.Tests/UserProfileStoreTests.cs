using ChatClient.Api.Services.BuiltIn;
using Microsoft.Extensions.Configuration;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class UserProfileStoreTests
{
    [Fact]
    public async Task NewProfile_IsEmptyWithoutDefaults_AndAbsentKeyIsNotAnError()
    {
        using var fixture = new ProfileFixture();
        var profile = fixture.CreateStore();

        Assert.Empty(await profile.GetAllAsync(TestContext.Current.CancellationToken));
        var (exists, value) = await profile.GetAsync("unknown", TestContext.Current.CancellationToken);
        Assert.False(exists);
        Assert.Null(value);
        Assert.False(File.Exists(profile.FilePath));
    }

    [Fact]
    public async Task SetGetAndDelete_NormalizeValuesAndKeys_AndPersistAcrossInstances()
    {
        using var fixture = new ProfileFixture();
        var first = fixture.CreateStore();

        await first.SetAsync(" DisplayName ", "  Alice  ", TestContext.Current.CancellationToken);
        await first.SetAsync("displayname", " Dmitry ", TestContext.Current.CancellationToken);
        await first.SetAsync(" City ", " Malaga ", TestContext.Current.CancellationToken);
        var second = fixture.CreateStore();

        Assert.Equal("Dmitry", (await second.GetAsync("DISPLAYNAME", TestContext.Current.CancellationToken)).Value);
        Assert.Equal("Malaga", (await second.GetAsync("city", TestContext.Current.CancellationToken)).Value);
        Assert.Equal(2, (await second.GetAllAsync(TestContext.Current.CancellationToken)).Count);
        Assert.Equal("Dmitry", (await second.GetAllAsync(TestContext.Current.CancellationToken))["DisplayName"]);

        var deleted = await second.SetAsync("displayname", "  ", TestContext.Current.CancellationToken);
        Assert.True(deleted.Deleted);
        Assert.Null(deleted.Value);
        Assert.True((await second.SetAsync("displayname", null, TestContext.Current.CancellationToken)).Deleted);
        Assert.False((await first.GetAsync("displayName", TestContext.Current.CancellationToken)).Exists);
        Assert.Equal("Malaga", (await first.GetAsync("city", TestContext.Current.CancellationToken)).Value);
    }

    [Fact]
    public async Task Save_ReplacesAllRowsAndKeepsAStableFlatJson()
    {
        using var fixture = new ProfileFixture();
        var profile = fixture.CreateStore();
        await profile.SetAsync("removed", "old", TestContext.Current.CancellationToken);

        await profile.SaveAsync([
            new(" z ", " last "),
            new("A", " first "),
            new("empty", "  ")
        ], TestContext.Current.CancellationToken);

        Assert.Equal(2, (await profile.GetAllAsync(TestContext.Current.CancellationToken)).Count);
        Assert.False((await profile.GetAllAsync(TestContext.Current.CancellationToken)).ContainsKey("removed"));
        var json = await File.ReadAllTextAsync(profile.FilePath, TestContext.Current.CancellationToken);
        Assert.True(json.IndexOf("\"A\"", StringComparison.Ordinal) <
                    json.IndexOf("\"z\"", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.String, document.RootElement.GetProperty("A").ValueKind);
        Assert.False(document.RootElement.TryGetProperty("values", out _));
    }

    [Fact]
    public async Task Save_RejectsDuplicatesWithoutChangingExistingProfile()
    {
        using var fixture = new ProfileFixture();
        var profile = fixture.CreateStore();
        await profile.SetAsync("name", "Alice", TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => profile.SaveAsync([
            new("Name", "Bob"),
            new(" name ", "Charlie")
        ], TestContext.Current.CancellationToken));

        Assert.Equal("Alice", (await profile.GetAsync("name", TestContext.Current.CancellationToken)).Value);
        await Assert.ThrowsAsync<ArgumentException>(() => profile.SetAsync(" ", "bad", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => profile.GetAsync("", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LegacyDocument_MigratesOnlyValues_AndSavesBackup()
    {
        using var fixture = new ProfileFixture();
        var profile = fixture.CreateStore();
        Directory.CreateDirectory(Path.GetDirectoryName(profile.FilePath)!);
        var legacy = """
            {
              "serverDescription": "old",
              "definitions": [{"key":"name","defaultValue":"Default"}],
              "values": {"name":" Dmitry ", "city":" Malaga ", "empty":" "},
              "memories": [{"id":"1","text":"not migrated"}]
            }
            """;
        await File.WriteAllTextAsync(profile.FilePath, legacy, TestContext.Current.CancellationToken);

        var values = await profile.GetAllAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, values.Count);
        Assert.Equal("Dmitry", values["name"]);
        Assert.Equal("Malaga", values["city"]);
        Assert.DoesNotContain("Default", values.Values);
        var backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(profile.FilePath)!, "user_profile.json.legacy-*.bak"));
        Assert.Equal(legacy, await File.ReadAllTextAsync(backup, TestContext.Current.CancellationToken));
        var migrated = await File.ReadAllTextAsync(profile.FilePath, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("memories", migrated);
        Assert.DoesNotContain("definitions", migrated);
        Assert.Equal(2, (await fixture.CreateStore().GetAllAsync(TestContext.Current.CancellationToken)).Count);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(profile.FilePath)!, "*.bak"));
    }

    [Fact]
    public async Task FlatLegacyMap_IsReadAsProfile()
    {
        using var fixture = new ProfileFixture();
        var profile = fixture.CreateStore();
        Directory.CreateDirectory(Path.GetDirectoryName(profile.FilePath)!);
        await File.WriteAllTextAsync(profile.FilePath, """{"displayName":" Alice ","age":35,"active":true,"unused":null}""", TestContext.Current.CancellationToken);

        var values = await profile.GetAllAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Alice", values["displayName"]);
        Assert.Equal("35", values["age"]);
        Assert.Equal("true", values["active"]);
        Assert.False(values.ContainsKey("unused"));
    }

    [Fact]
    public async Task ConcurrentWriters_DoNotLoseUpdatesAcrossStoreInstances()
    {
        using var fixture = new ProfileFixture();
        var stores = Enumerable.Range(0, 12).Select(_ => fixture.CreateStore()).ToArray();
        await Task.WhenAll(stores.Select((store, index) =>
            store.SetAsync($"key{index}", $"value{index}")));

        Assert.Equal(12, (await fixture.CreateStore().GetAllAsync(TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public async Task EntryLimit_RejectsSetAndSaveWithoutChangingFile()
    {
        using var fixture = new ProfileFixture();
        var profile = fixture.CreateStore();
        var rows = Enumerable.Range(0, UserProfileStore.MaxEntries)
            .Select(i => new KeyValuePair<string, string>($"key{i}", "value")).ToArray();
        await profile.SaveAsync(rows, TestContext.Current.CancellationToken);
        var before = await File.ReadAllTextAsync(profile.FilePath, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => profile.SetAsync("extra", "value", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => profile.SaveAsync(rows.Append(new("extra", "value")), TestContext.Current.CancellationToken));
        Assert.Equal(before, await File.ReadAllTextAsync(profile.FilePath, TestContext.Current.CancellationToken));
        await profile.SetAsync("KEY0", "updated", TestContext.Current.CancellationToken);
        Assert.Equal(UserProfileStore.MaxEntries, (await profile.GetAllAsync(TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public async Task CharacterLimit_IncludesKeysAndValues_AndRejectsAtomicReplacement()
    {
        using var fixture = new ProfileFixture();
        var profile = fixture.CreateStore();
        await profile.SetAsync("k", new string('x', UserProfileStore.MaxCharacters - 1), TestContext.Current.CancellationToken);
        var before = await File.ReadAllTextAsync(profile.FilePath, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => profile.SetAsync("k", new string('x', UserProfileStore.MaxCharacters), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => profile.SaveAsync([new("key", new string('x', UserProfileStore.MaxCharacters))], TestContext.Current.CancellationToken));
        Assert.Equal(before, await File.ReadAllTextAsync(profile.FilePath, TestContext.Current.CancellationToken));
        await profile.SetAsync("k", "", TestContext.Current.CancellationToken);
        Assert.Empty(await profile.GetAllAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OversizedExistingProfile_RemainsReadableAndCanBeReduced()
    {
        using var fixture = new ProfileFixture();
        var profile = fixture.CreateStore();
        Directory.CreateDirectory(Path.GetDirectoryName(profile.FilePath)!);
        var original = JsonSerializer.Serialize(Enumerable.Range(0, 51)
            .ToDictionary(i => $"key{i}", _ => new string('x', 100)));
        await File.WriteAllTextAsync(profile.FilePath, original, TestContext.Current.CancellationToken);

        Assert.Equal(51, (await profile.GetAllAsync(TestContext.Current.CancellationToken)).Count);
        Assert.Equal(original, await File.ReadAllTextAsync(profile.FilePath, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => profile.SetAsync("extra", "value", TestContext.Current.CancellationToken));
        Assert.Equal(original, await File.ReadAllTextAsync(profile.FilePath, TestContext.Current.CancellationToken));
        await profile.SaveAsync([new("key0", "retained")], TestContext.Current.CancellationToken);
        Assert.Equal("retained", (await profile.GetAsync("KEY0", TestContext.Current.CancellationToken)).Value);
    }

    [Fact]
    public void OpenDefault_UsesSharedHostConfigurationAndPreservesLegacyOverride()
    {
        using var fixture = new ProfileFixture();
        var expected = fixture.CreateStore().FilePath;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["UserProfile:FilePath"] = expected }).Build();
        Assert.Equal(expected, UserProfileStore.OpenDefault(configuration).FilePath);

        configuration["UserProfilePrefs:FilePath"] = expected;
        configuration["UserProfile:FilePath"] = expected + ".new";
        Assert.Equal(expected, UserProfileStore.OpenDefault(configuration).FilePath);
    }

    private sealed class ProfileFixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "ollamachat-profile-tests", Guid.NewGuid().ToString("N"));

        public UserProfileStore CreateStore() => new(Path.Combine(_root, "UserData", "user_profile.json"));

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
