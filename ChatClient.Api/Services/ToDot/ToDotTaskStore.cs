using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChatClient.Api.Services.ToDot;

internal enum ToDotTaskState { Queued, Running, Ready, Delivering, Delivered, DeliveryFailed }

internal sealed record ToDotTask(
    Guid Id, [property: JsonPropertyName("DotChatId")] Guid ToDotChatId, Guid TopicChatId, string Topic, string Request, DateTimeOffset Created,
    ToDotTaskState State = ToDotTaskState.Queued, Guid? RunId = null, string? Result = null,
    string? Error = null, Guid? DeliveryRunId = null, Guid? OriginalMessageId = null, string? OriginalUserMessage = null, bool RecallMemory = false);

/// <summary>One atomic record per accepted request; no independent topic registry.</summary>
internal static class ToDotTaskStore
{
    // This directory and record key are stable storage-format identifiers, not the agent name.
    private static string DirectoryPath(string root) => Path.Combine(root, ".dot-tasks");

    public static async Task SaveAsync(string root, ToDotTask task, CancellationToken token)
    {
        var directory = DirectoryPath(root);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{task.Id:N}.json");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(task), token);
            File.Move(temporary, path, true);
            if (task.State == ToDotTaskState.Delivered)
            {
                var archive = Path.Combine(directory, "delivered");
                Directory.CreateDirectory(archive);
                File.Move(path, Path.Combine(archive, Path.GetFileName(path)), true);
            }
        }
        finally { File.Delete(temporary); }
    }

    public static async Task<IReadOnlyList<ToDotTask>> ReadAsync(string root, CancellationToken token, bool includeDelivered = true, Action<string, Exception>? onInvalidRecord = null)
    {
        var directory = DirectoryPath(root);
        if (!Directory.Exists(directory))
            return [];
        var tasks = new List<ToDotTask>();
        var files = Directory.EnumerateFiles(directory, "*.json");
        var archive = Path.Combine(directory, "delivered");
        if (includeDelivered && Directory.Exists(archive))
            files = files.Concat(Directory.EnumerateFiles(archive, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(128));
        foreach (var path in files)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var task = JsonSerializer.Deserialize<ToDotTask>(await File.ReadAllTextAsync(path, token));
                if (task is null || task.Id == Guid.Empty || task.ToDotChatId == Guid.Empty || task.TopicChatId == Guid.Empty ||
                    string.IsNullOrWhiteSpace(task.Topic) || string.IsNullOrWhiteSpace(task.Request) || !Enum.IsDefined(task.State))
                    throw new JsonException("Incomplete ToDot task record.");
                tasks.Add(task);
            }
            catch (FileNotFoundException) { }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // Leave the record for manual repair; one bad file must not block other requests.
                onInvalidRecord?.Invoke(path, ex);
            }
        }
        return tasks.GroupBy(t => t.Id).Select(g => g.OrderByDescending(t => t.State).First())
            .OrderBy(t => t.Created).ThenBy(t => t.Id).ToArray();
    }
}
