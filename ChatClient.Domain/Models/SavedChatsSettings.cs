using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

public sealed class SavedChatsSettings
{
    public const int DefaultDreamingIdleMinutes = 15;
    public const int MinimumDreamingIdleMinutes = 1;
    public const int MaximumDreamingIdleMinutes = 1440;

    public static bool IsValidDreamingIdleMinutes(int minutes) =>
        minutes is >= MinimumDreamingIdleMinutes and <= MaximumDreamingIdleMinutes;

    [JsonPropertyName("autoSaveEnabled")]
    public bool AutoSaveEnabled { get; set; } = true;

    [JsonPropertyName("dreamingEnabled")]
    public bool DreamingEnabled { get; set; }

    [JsonPropertyName("dreamingIdleMinutes")]
    public int DreamingIdleMinutes { get; set; } = DefaultDreamingIdleMinutes;

    [JsonPropertyName("storageRoot")]
    public string StorageRoot { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OllamaChat", "Chats");

    [JsonPropertyName("titleGeneration")]
    public ChatTitleGenerationSettings TitleGeneration { get; set; } = new();
}

public sealed class ChatTitleGenerationSettings
{
    [JsonPropertyName("serverId")]
    public Guid? ServerId { get; set; }

    [JsonPropertyName("modelName")]
    public string? ModelName { get; set; }

    [JsonPropertyName("prompt")]
    public string Prompt { get; set; } = string.Empty;
}
