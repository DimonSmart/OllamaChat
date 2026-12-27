using System.Text.Json.Serialization;

namespace ChatClient.Domain.Models;

public abstract class AgentModelBase
{
    private string? _runtimeAgentId;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string AgentName { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string? ShortName { get; set; }
    public string? AvatarText { get; set; }
    public string? ModelName { get; set; }
    public Guid? LlmId { get; set; }
    public double? Temperature { get; set; }
    public double? RepeatPenalty { get; set; }
    public Guid? TodoProviderProfileId { get; set; }
    public Guid? AgentModeProviderProfileId { get; set; }
    public Guid? FileAccessProviderProfileId { get; set; }
    public Guid? SkillsProviderProfileId { get; set; }
    public Guid? CompactionProfileId { get; set; }
    public Guid? RagProviderProfileId { get; set; }
    public List<Guid> BackgroundAgentIds { get; set; } = [];
    public bool EnableShell { get; set; }
    public bool EnableFileMemory { get; set; }
    public bool EnableDynamicToolSelection { get; set; }
    public string DynamicToolEmbeddingModel { get; set; } = "multilingual-e5-small";
    public bool ContinueUntilTodosComplete { get; set; }
    public int MaxTodoCompletionIterations { get; set; } = 10;
    public List<McpServerSessionBinding> McpServerBindings { get; set; } = [];
    public List<Guid> KnowledgeStoreIds { get; set; } = [];
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public string? RuntimeAgentId
    {
        get => _runtimeAgentId;
        set => _runtimeAgentId = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    [JsonIgnore]
    public string StableAgentId => Id == Guid.Empty ? string.Empty : Id.ToString("N");

    [JsonIgnore]
    public string AgentId => RuntimeAgentId ?? StableAgentId;

    protected AgentModelBase() { }

    protected AgentModelBase(AgentModelBase source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Id = source.Id;
        AgentName = source.AgentName;
        Summary = source.Summary;
        Content = source.Content;
        ShortName = source.ShortName;
        AvatarText = source.AvatarText;
        ModelName = source.ModelName;
        LlmId = source.LlmId;
        Temperature = source.Temperature;
        RepeatPenalty = source.RepeatPenalty;
        TodoProviderProfileId = source.TodoProviderProfileId;
        AgentModeProviderProfileId = source.AgentModeProviderProfileId;
        FileAccessProviderProfileId = source.FileAccessProviderProfileId;
        SkillsProviderProfileId = source.SkillsProviderProfileId;
        CompactionProfileId = source.CompactionProfileId;
        RagProviderProfileId = source.RagProviderProfileId;
        BackgroundAgentIds = source.BackgroundAgentIds.ToList();
        EnableShell = source.EnableShell;
        EnableFileMemory = source.EnableFileMemory;
        EnableDynamicToolSelection = source.EnableDynamicToolSelection;
        DynamicToolEmbeddingModel = source.DynamicToolEmbeddingModel;
        ContinueUntilTodosComplete = source.ContinueUntilTodosComplete;
        MaxTodoCompletionIterations = source.MaxTodoCompletionIterations;
        RuntimeAgentId = source.RuntimeAgentId;
        McpServerBindings = source.McpServerBindings.Select(static binding => binding.Clone()).ToList();
        KnowledgeStoreIds = source.KnowledgeStoreIds.ToList();
        CreatedAt = source.CreatedAt;
        UpdatedAt = source.UpdatedAt;
    }

    public override string ToString() => AgentName;
}
