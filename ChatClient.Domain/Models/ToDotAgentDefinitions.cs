namespace ChatClient.Domain.Models;

/// <summary>The shipped ToDot coordinator and its reusable topic-agent definition.</summary>
public static class ToDotAgentDefinitions
{
    public static readonly Guid ToDotId = Guid.Parse("6df70f81-8b09-44c8-8ee8-dca525353c11");
    public static readonly Guid McpServerId = Guid.Parse("6df70f81-8b09-44c8-8ee8-dca525353c13");
    public const string McpServerName = "Built-in ToDot";
    public const string McpServerKey = "built-in-todot";
    public const string OutstandingTasksTool = "list_todot_tasks";
    public const string ReportTool = "report_to_todot";
    public const string CancelTaskTool = "cancel_todot_task";

    public static readonly Guid TopicId = Guid.Parse("6df70f81-8b09-44c8-8ee8-dca525353c12");

    public static bool IsToDot(string? id) => Guid.TryParse(id, out var value) && value == ToDotId;
    public static bool IsTopic(string? id) => Guid.TryParse(id, out var value) && value == TopicId;

    // Names are presentation; the identities of the shipped agents never change.
    public static string CurrentAgentName(Guid id, string name) =>
        id == ToDotId && name == "Dot" ? "ToDot" :
        id == TopicId && name == "Dot/Topic Agent" ? "ToDot/Topic Agent" : name;

    public static string CurrentSavedAgentName(SavedChatRuntimeReference? reference, string name) =>
        reference?.Kind == "SavedAgent" && Guid.TryParse(reference.Id, out var id) ? CurrentAgentName(id, name) : name;

    public static string CurrentSavedTitle(SavedChatRuntimeReference? reference, string title) =>
        reference?.Kind == "SavedAgent" && IsToDot(reference.Id) && title == "Dot" ? "ToDot" : title;

    public static string CurrentToolName(string name) => name.Trim().ToLowerInvariant() switch
    {
        "list_dot_tasks" => OutstandingTasksTool,
        "report_to_dot" => ReportTool,
        _ => name
    };
}
