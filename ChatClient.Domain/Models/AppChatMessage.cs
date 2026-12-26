using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

public class AppChatMessage : IAppChatMessage
{
    public Guid Id { get; set; }
    public string Content { get; set; }
    public DateTime MsgDateTime { get; set; }
    public AppChatRole Role { get; set; }
    public string? AgentId { get; set; }
    public string? AgentName { get; set; }
    public string? Statistics { get; set; }
    public ChatRunUsage? Usage { get; set; }
    public bool IsCanceled { get; set; }
    public SteeringMessageMetadata? Steering { get; set; }
    public ChatContextMarkEvent? ContextMarkEvent { get; set; }
    // The existing JSON key is a saved-chat format contract.
    [JsonPropertyName("DotDelivery"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToDotDeliveryMetadata? ToDotDelivery { get; set; }
    public IReadOnlyList<AppChatMessageFile> Files { get; set; } = [];
    public IReadOnlyCollection<ToolInvocationViewState> ToolInvocations { get; set; } = [];
    public IReadOnlyCollection<RagRetrievalTrace> RagRetrievals { get; set; } = [];
    public bool IsStreaming => false;

    public bool Equals(IAppChatMessage? other)
    {
        if (other is null)
            return false;
        return Id == other.Id;
    }

    public override bool Equals(object? obj)
    {
        return obj is IAppChatMessage other && Equals(other);
    }

    public override int GetHashCode()
    {
        return Id.GetHashCode();
    }
    [JsonConstructor]
    public AppChatMessage()
    {
        Id = Guid.NewGuid();
        Content = string.Empty;
        MsgDateTime = DateTime.UtcNow;
        Role = AppChatRole.User;
        Files = [];
    }

    /// <summary>
    /// Creates a new AppChatMessage by copying an existing IAppChatMessage, preserving its Id.
    /// </summary>
    /// <param name="message">The source message to copy from</param>
    public AppChatMessage(IAppChatMessage message)
    {
        Id = message.Id;
        Content = message.Content;
        MsgDateTime = message.MsgDateTime;
        Role = message.Role;
        AgentId = message.AgentId;
        AgentName = message.AgentName;
        Statistics = message.Statistics;
        Usage = message.Usage;
        IsCanceled = message.IsCanceled;
        Steering = message.Steering?.Clone();
        ContextMarkEvent = message.ContextMarkEvent;
        ToDotDelivery = message.ToDotDelivery;
        Files = message.Files;
        ToolInvocations = message.ToolInvocations.ToList();
        RagRetrievals = message.RagRetrievals.ToList();
    }

    public AppChatMessage(
        string content,
        DateTime msgDateTime,
        AppChatRole role,
        string? statistics = null,
        IReadOnlyList<AppChatMessageFile>? files = null,
        IReadOnlyCollection<ToolInvocationViewState>? toolInvocations = null,
        string? agentId = null,
        string? agentName = null,
        IReadOnlyCollection<RagRetrievalTrace>? ragRetrievals = null,
        ChatRunUsage? usage = null)
    {
        Id = Guid.NewGuid();
        Content = content ?? string.Empty;
        MsgDateTime = msgDateTime;
        Role = role;
        AgentId = agentId;
        AgentName = agentName;
        Statistics = statistics;
        Usage = usage;
        Files = files ?? [];
        ToolInvocations = toolInvocations ?? [];
        RagRetrievals = ragRetrievals ?? [];
    }
}
