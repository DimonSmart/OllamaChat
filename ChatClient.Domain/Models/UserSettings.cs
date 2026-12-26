using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

public class UserSettings
{
    [JsonPropertyName("defaultChatMessage")]
    public string DefaultChatMessage { get; set; } = string.Empty;

    [JsonPropertyName("defaultMultiAgentChatMessage")]
    public string DefaultMultiAgentChatMessage { get; set; } = string.Empty;

    [JsonPropertyName("userName")]
    public string UserName { get; set; } = string.Empty;

    [JsonPropertyName("agentName")]
    public string AgentName { get; set; } = string.Empty;

    [JsonPropertyName("defaultModel")]
    public ServerModelSelection DefaultModel { get; set; } = new(null, null);

    [JsonPropertyName("defaultModelContextWindowTokens")]
    public int DefaultModelContextWindowTokens { get; set; } = ModelRuntimeLimitsDefaults.DefaultContextWindowTokens;

    [JsonPropertyName("mcpSamplingTimeoutSeconds")]
    public int McpSamplingTimeoutSeconds { get; set; } = 30 * 60;

    [JsonPropertyName("chatHistoryMode")]
    public AppChatHistoryMode ChatHistoryMode { get; set; } = AppChatHistoryMode.None;

    [JsonPropertyName("embedding")]
    public EmbeddingSettings Embedding { get; set; } = new();

    [JsonPropertyName("voiceInput")]
    public VoiceInputSettings VoiceInput { get; set; } = new();

    [JsonPropertyName("workspacesRoot")]
    public string WorkspacesRoot { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OllamaChat", "Workspaces");

    [JsonPropertyName("toDotRouting")]
    public ToDotRoutingSettings ToDotRouting { get; set; } = new();

    [JsonPropertyName("savedChats")]
    public SavedChatsSettings SavedChats { get; set; } = new();
}
