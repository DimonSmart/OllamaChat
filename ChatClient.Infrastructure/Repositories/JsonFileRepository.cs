using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Text.Json;

namespace ChatClient.Infrastructure.Repositories;

public class JsonFileRepository<T>
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileLocks = new();

    private readonly string _filePath;
    private readonly string _lockKey;
    private readonly ILogger _logger;
    private readonly JsonSerializerOptions _options;
    private readonly bool _atomicWrites;
    private readonly bool _rejectNullRead;

    public JsonFileRepository(string filePath, ILogger logger, JsonSerializerOptions? options = null,
        bool atomicWrites = false, bool rejectNullRead = false, bool deferDirectoryCreation = false)
    {
        _filePath = Path.GetFullPath(filePath);
        _lockKey = OperatingSystem.IsWindows() ? _filePath.ToUpperInvariant() : _filePath;
        _logger = logger;
        _options = options ?? new JsonSerializerOptions { WriteIndented = true };
        _atomicWrites = atomicWrites;
        _rejectNullRead = rejectNullRead;
        var directory = Path.GetDirectoryName(_filePath);
        if (!deferDirectoryCreation && !string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    public bool Exists => File.Exists(_filePath);

    public Task<T?> ReadAsync(CancellationToken cancellationToken = default) =>
        ExecuteWithFileLockAsync(
            () => ReadInternalAsync(cancellationToken),
            $"Error reading {_filePath}",
            cancellationToken);

    public Task WriteAsync(T data, CancellationToken cancellationToken = default) =>
        ExecuteWithFileLockAsync(
            () => WriteInternalAsync(data, cancellationToken),
            $"Error writing {_filePath}",
            cancellationToken);

    public Task DeleteAsync(CancellationToken cancellationToken = default) =>
        ExecuteWithFileLockAsync(
            () =>
            {
                if (File.Exists(_filePath))
                    File.Delete(_filePath);

                return Task.CompletedTask;
            },
            $"Error deleting {_filePath}",
            cancellationToken);

    public Task UpdateAsync(Func<T, Task> update, T defaultValue, CancellationToken cancellationToken = default) =>
        MutateAsync(async data =>
        {
            await update(data);
            return true;
        }, defaultValue, cancellationToken);

    public Task<T> MutateAsync(Func<T, Task<bool>> mutation, T defaultValue, CancellationToken cancellationToken = default) =>
        ExecuteWithFileLockAsync(
            async () =>
            {
                var data = await ReadInternalAsync(cancellationToken) ?? defaultValue;
                if (await mutation(data))
                    await WriteInternalAsync(data, cancellationToken);
                return data;
            },
            $"Error updating {_filePath}",
            cancellationToken);

    private async Task<T?> ReadInternalAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
            return default;

        var json = await File.ReadAllTextAsync(_filePath, cancellationToken);
        var data = JsonSerializer.Deserialize<T>(json, _options);
        if (_rejectNullRead && data is null)
            throw new InvalidDataException($"JSON in {_filePath} must not be null.");
        return data;
    }

    private async Task WriteInternalAsync(T data, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(data, _options);
        if (!_atomicWrites)
        {
            await File.WriteAllTextAsync(_filePath, json, cancellationToken);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        // Serialize completely before touching the destination; preserve it on write failure.
        var temporary = Path.Combine(Path.GetDirectoryName(_filePath)!,
            "." + Path.GetFileName(_filePath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, json, cancellationToken);
            File.Move(temporary, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private async Task<TValue> ExecuteWithFileLockAsync<TValue>(
        Func<Task<TValue>> operation,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var fileLock = FileLocks.GetOrAdd(_lockKey, static _ => new SemaphoreSlim(1, 1));
        await fileLock.WaitAsync(cancellationToken);
        try
        {
            return await operation();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, errorMessage);
            throw;
        }
        finally
        {
            fileLock.Release();
        }
    }

    private async Task ExecuteWithFileLockAsync(
        Func<Task> operation,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        await ExecuteWithFileLockAsync(
            async () =>
            {
                await operation();
                return true;
            },
            errorMessage,
            cancellationToken);
    }
}
