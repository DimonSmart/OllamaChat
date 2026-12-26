using System.Text.Json;

namespace ChatClient.Api.Services.Dot;

internal enum DotTaskState { Queued, Running, Ready, Delivering, Delivered, DeliveryFailed }

internal sealed record DotTask(
    Guid Id, Guid DotChatId, Guid TopicChatId, string Topic, string Request, DateTimeOffset Created,
    DotTaskState State = DotTaskState.Queued, Guid? RunId = null, string? Result = null,
    string? Error = null, Guid? DeliveryRunId = null, Guid? OriginalMessageId = null, string? OriginalUserMessage = null, bool RecallMemory = false);

/// <summary>One atomic record per accepted request; no independent topic registry.</summary>
internal static class DotTaskStore
{
    private static string DirectoryPath(string root) => Path.Combine(root, ".dot-tasks");

    public static async Task SaveAsync(string root, DotTask task, CancellationToken token)
    {
        var directory = DirectoryPath(root);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{task.Id:N}.json");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(task), token);
            File.Move(temporary, path, true);
            if (task.State == DotTaskState.Delivered)
            {
                var archive = Path.Combine(directory, "delivered");
                Directory.CreateDirectory(archive);
                File.Move(path, Path.Combine(archive, Path.GetFileName(path)), true);
            }
        }
        finally { File.Delete(temporary); }
    }

    public static async Task<IReadOnlyList<DotTask>> ReadAsync(string root, CancellationToken token, bool includeDelivered = true)
    {
        var directory = DirectoryPath(root);
        if (!Directory.Exists(directory)) return [];
        var tasks = new List<DotTask>();
        var files = Directory.EnumerateFiles(directory, "*.json");
        var archive = Path.Combine(directory, "delivered");
        if (includeDelivered && Directory.Exists(archive))
            files = files.Concat(Directory.EnumerateFiles(archive, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(128));
        foreach (var path in files)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (JsonSerializer.Deserialize<DotTask>(await File.ReadAllTextAsync(path, token)) is { } task)
                    tasks.Add(task);
            }
            catch (FileNotFoundException) { }
        }
        return tasks.GroupBy(t => t.Id).Select(g => g.OrderByDescending(t => t.State).First())
            .OrderBy(t => t.Created).ThenBy(t => t.Id).ToArray();
    }
}
