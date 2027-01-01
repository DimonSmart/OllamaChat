using ChatClient.Application.Repositories;
using ChatClient.Domain.Models;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Text.Json;

namespace ChatClient.Infrastructure.Repositories;

public sealed class FileSavedChatRepository(ILogger<FileSavedChatRepository> logger) : ISavedChatRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileGates = new(PathComparer);
    private readonly ConcurrentDictionary<string, CachedSummary> summaries = new(PathComparer);

    private readonly record struct FileStamp(long Length, DateTime LastWriteUtc);
    private sealed record CachedSummary(FileStamp Stamp, SavedChatSummary? Summary);

    public Task SaveAsync(string storageRoot, SavedChatDocument chat, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        var target = GetPath(storageRoot, chat.Id);
        return WithFileGateAsync(target, () => WriteAsync(target, chat, cancellationToken), cancellationToken);
    }

    public async Task<SavedChatDocument?> GetAsync(string storageRoot, Guid id, CancellationToken cancellationToken = default)
    {
        var path = GetPath(storageRoot, id);
        return await WithFileGateAsync(path, async () =>
        {
            if (!File.Exists(path))
                return null;
            var document = await ReadRequiredAsync(path, cancellationToken);
            document.StorageRoot = Path.GetFullPath(storageRoot);
            return document;
        }, cancellationToken);
    }

    public async Task UpdateAsync(string storageRoot, Guid id, Func<SavedChatDocument, SavedChatDocument> update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        var target = GetPath(storageRoot, id);
        await WithFileGateAsync(target, async () =>
        {
            var current = await ReadRequiredAsync(target, cancellationToken);
            // Freeze the legacy activity timestamp before a metadata-only edit changes UpdatedAtUtc.
            current.LastActivityAtUtc ??= current.UpdatedAtUtc;
            var updated = update(current) ?? throw new InvalidOperationException("Saved chat update returned no document.");
            if (updated.Id != id)
                throw new InvalidOperationException("A saved chat update cannot change its identifier.");
            await WriteAsync(target, updated, cancellationToken);
        }, cancellationToken);
    }

    public Task SaveCheckpointAsync(string storageRoot, SavedChatDocument chat, CancellationToken cancellationToken = default) =>
        WriteCheckpointAsync(storageRoot, chat, mustExist: false, cancellationToken);

    public Task<bool> UpdateCheckpointAsync(string storageRoot, SavedChatDocument chat, CancellationToken cancellationToken = default) =>
        WriteCheckpointAsync(storageRoot, chat, mustExist: true, cancellationToken);

    private Task<bool> WriteCheckpointAsync(string storageRoot, SavedChatDocument chat, bool mustExist, CancellationToken cancellationToken)
    {
        var target = GetPath(storageRoot, chat.Id);
        return WithFileGateAsync(target, async () =>
        {
            if (File.Exists(target))
            {
                var current = await ReadRequiredAsync(target, cancellationToken);
                chat.TopicDescription = current.TopicDescription;
                if (current.IsTitleManual)
                {
                    chat.Title = current.Title;
                    chat.IsTitleManual = true;
                }
            }
            else if (mustExist)
                return false;
            await WriteAsync(target, chat, cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task DeleteAsync(string storageRoot, Guid id, CancellationToken cancellationToken = default)
    {
        var target = GetPath(storageRoot, id);
        return WithFileGateAsync(target, () =>
        {
            if (File.Exists(target))
                File.Delete(target);
            summaries.TryRemove(target, out _);
            return Task.CompletedTask;
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<SavedChatSummary>> GetAllAsync(string storageRoot, CancellationToken cancellationToken = default)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storageRoot));
        var paths = Directory.Exists(root) ? Directory.GetFiles(root, "*.json") : [];
        var items = new List<SavedChatSummary>(paths.Length);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var summary = await WithFileGateAsync(path, () => GetSummaryAsync(path, cancellationToken), cancellationToken);
                if (summary is not null)
                    items.Add(summary);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
            {
                logger.LogWarning(ex, "Skipping unreadable saved chat file {Path}.", path);
            }
        }

        // Do not retain deleted files (including files removed outside the application).
        foreach (var path in summaries.Keys)
            if (PathComparer.Equals(Path.GetDirectoryName(path), root) && !File.Exists(path))
                summaries.TryRemove(path, out _);

        return items.OrderByDescending(static item => item.UpdatedAtUtc).ToList();
    }

    private async Task<SavedChatSummary?> GetSummaryAsync(string path, CancellationToken cancellationToken)
    {
        var stamp = ReadStamp(path);
        if (stamp is null)
            return null;
        if (summaries.TryGetValue(path, out var cached) && cached.Stamp == stamp)
            return cached.Summary;

        using var stream = File.OpenRead(path);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = json.RootElement;
        SavedChatSummary? summary = null;
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String && idValue.TryGetGuid(out var id) &&
            root.TryGetProperty("title", out var titleValue) &&
            root.TryGetProperty("updatedAtUtc", out var updatedValue) &&
            root.TryGetProperty("launch", out var launch) && launch.ValueKind == JsonValueKind.Object &&
            launch.TryGetProperty("agentName", out var agentNameValue) &&
            !string.IsNullOrWhiteSpace(agentNameValue.GetString()))
        {
            var updated = updatedValue.GetDateTime();
            var created = root.TryGetProperty("createdAtUtc", out var createdValue) ? createdValue.GetDateTime() : updated;
            SavedChatRuntimeReference? reference = launch.TryGetProperty("runtimeReference", out var runtime)
                ? runtime.Deserialize<SavedChatRuntimeReference>(JsonOptions) : null;
            Guid? parentChatId = root.TryGetProperty("parentChatId", out var parentValue) &&
                                 parentValue.ValueKind == JsonValueKind.String &&
                                 parentValue.TryGetGuid(out var parentId) ? parentId : null;
            DateTime? lastActivity = root.TryGetProperty("lastActivityAtUtc", out var activityValue) &&
                                     activityValue.ValueKind == JsonValueKind.String && activityValue.TryGetDateTime(out var activity)
                ? activity : null;
            var workspace = launch.TryGetProperty("overrides", out var overrides) && overrides.ValueKind == JsonValueKind.Object &&
                            overrides.TryGetProperty("workspacePath", out var workspaceValue) && workspaceValue.ValueKind == JsonValueKind.String
                ? workspaceValue.GetString() : null;
            summary = new SavedChatSummary(id, ToDotAgentDefinitions.CurrentSavedTitle(reference, titleValue.GetString() ?? "New chat"),
                ToDotAgentDefinitions.CurrentSavedAgentName(reference, agentNameValue.GetString()!), updated, created,
                reference, parentChatId,
                root.TryGetProperty("topicDescription", out var description) && description.ValueKind == JsonValueKind.String ? description.GetString() : null,
                lastActivity, workspace);
        }

        // Only cache a snapshot if no external writer changed the file during the read.
        if (ReadStamp(path) == stamp)
            summaries[path] = new CachedSummary(stamp.Value, summary);
        return summary;
    }

    private static FileStamp? ReadStamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc) : null;
    }

    private static string GetPath(string root, Guid id) => Path.Combine(Path.GetFullPath(root), $"{id:N}.json");

    private static async Task<SavedChatDocument> ReadRequiredAsync(string path, CancellationToken cancellationToken)
    {
        var document = JsonSerializer.Deserialize<SavedChatDocument>(await File.ReadAllTextAsync(path, cancellationToken), JsonOptions)
            ?? throw new InvalidDataException("Saved chat file is invalid.");
        if (document.FormatVersion > SavedChatDocument.CurrentFormatVersion)
            throw new InvalidDataException("The saved chat format is newer than this OllamaChat version.");
        if (document.FormatVersion != SavedChatDocument.CurrentFormatVersion)
            throw new InvalidDataException("Saved chat file is invalid.");
        if (document.Launch is { } launch)
        {
            document.Title = ToDotAgentDefinitions.CurrentSavedTitle(launch.RuntimeReference, document.Title);
            launch.AgentName = ToDotAgentDefinitions.CurrentSavedAgentName(launch.RuntimeReference, launch.AgentName);
        }
        return document;
    }

    private async Task WriteAsync(string target, SavedChatDocument chat, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(chat, JsonOptions), cancellationToken);
            File.Move(temporary, target, true);
            // The committed document already contains catalog metadata. Do not parse its transcript again.
            summaries.TryRemove(target, out _);
            try
            {
                if (ReadStamp(target) is { } stamp)
                {
                    var summary = chat.Launch is { } launch && !string.IsNullOrWhiteSpace(launch.AgentName)
                        ? new SavedChatSummary(chat.Id, ToDotAgentDefinitions.CurrentSavedTitle(launch.RuntimeReference, chat.Title ?? "New chat"),
                            ToDotAgentDefinitions.CurrentSavedAgentName(launch.RuntimeReference, launch.AgentName), chat.UpdatedAtUtc,
                            chat.CreatedAtUtc, launch.RuntimeReference, chat.ParentChatId, chat.TopicDescription, chat.LastActivityAtUtc, launch.Overrides?.WorkspacePath)
                        : null;
                    summaries[target] = new CachedSummary(stamp, summary);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Could not cache saved chat metadata for {Path}.", target);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch { }
        }
    }

    private static async Task<T> WithFileGateAsync<T>(string path, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        var gate = FileGates.GetOrAdd(Path.GetFullPath(path), static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await action();
        }
        finally { gate.Release(); }
    }

    private static Task WithFileGateAsync(string path, Func<Task> action, CancellationToken cancellationToken) =>
        WithFileGateAsync(path, async () =>
        {
            await action();
            return true;
        }, cancellationToken);
}
