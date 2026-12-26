using ChatClient.Infrastructure.Constants;
using ChatClient.Infrastructure.Helpers;
using ChatClient.Infrastructure.Repositories;
using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ChatClient.Api.Services.BuiltIn;

internal static class WebSearchCache
{
    private const string SearchCachePathConfigKey = "BuiltInWeb:SearchCachePath";
    private const string SearchCacheVersion = "v6";
    private static readonly TimeSpan SearchCacheTtl = TimeSpan.FromDays(1);
    private static readonly JsonSerializerOptions CacheJsonOptions = new() { WriteIndented = true };
    private static readonly Lazy<string> SearchCacheDirectory = new(ResolveSearchCacheDirectory);
    private static string? directoryOverrideForTests;

    private sealed record SearchCacheEntry(string Version, string Query, DateTimeOffset CachedAtUtc, List<WebSearchResult> Results);

    internal static async Task<WebSearchData?> TryReadAsync(string query, int limit, ILogger logger, CancellationToken token)
    {
        try
        {
            var cached = await Repository(query, logger).ReadAsync(token);
            if (cached is null || cached.Version != SearchCacheVersion ||
                !string.Equals(cached.Query?.Trim(), query.Trim(), StringComparison.OrdinalIgnoreCase) ||
                cached.CachedAtUtc + SearchCacheTtl <= DateTimeOffset.UtcNow ||
                cached.Results is not { Count: > 0 })
                return null;
            return new WebSearchData(query, cached.Results.Take(limit).ToArray());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Ignoring unavailable web search cache.");
            return null;
        }
    }

    internal static async Task StoreAsync(string query, IReadOnlyList<WebSearchResult> results, ILogger logger, CancellationToken token)
    {
        try
        {
            await Repository(query, logger).WriteAsync(
                new SearchCacheEntry(SearchCacheVersion, query, DateTimeOffset.UtcNow, results.ToList()), token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Search results are already available; an unwritable cache must not lose them.
            logger.LogDebug(ex, "Unable to cache web search results.");
        }
    }

    internal static void ResetDirectoryForTests(string? path) => directoryOverrideForTests = path;

    private static JsonFileRepository<SearchCacheEntry> Repository(string query, ILogger logger)
    {
        var normalized = query.Trim().ToLowerInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{SearchCacheVersion}\n{normalized}"))).ToLowerInvariant();
        var directory = string.IsNullOrWhiteSpace(directoryOverrideForTests) ? SearchCacheDirectory.Value : Path.GetFullPath(directoryOverrideForTests);
        return new JsonFileRepository<SearchCacheEntry>(Path.Combine(directory, $"{key}.json"),
            logger, CacheJsonOptions, atomicWrites: true, deferDirectoryCreation: true);
    }

    private static string ResolveSearchCacheDirectory()
    {
        var configuration = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true).Build();
        return StoragePathResolver.ResolveUserPath(configuration, configuration[SearchCachePathConfigKey],
            FilePathConstants.DefaultWebSearchCacheDirectory);
    }
}
