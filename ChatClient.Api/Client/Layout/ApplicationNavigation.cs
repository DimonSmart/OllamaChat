namespace ChatClient.Api.Client.Layout;

public enum ActivitySection { Chats, History, Workflows, ScheduledTasks, Agents, Knowledge, Settings, None }

internal static class ApplicationNavigation
{
    internal static ActivitySection SectionFor(Uri uri)
    {
        if (ChatRoutes.IsChat(uri)) return ActivitySection.Chats;
        return uri.AbsolutePath.TrimEnd('/').ToLowerInvariant() switch
        {
            "/chats" => ActivitySection.History,
            "/workflow-definitions" => ActivitySection.Workflows,
            "/scheduled-tasks" => ActivitySection.ScheduledTasks,
            "/agent-templates" or "/plugins" => ActivitySection.Agents,
            "/knowledge-stores" or "/vector-search" => ActivitySection.Knowledge,
            "/app-settings" or "/appearance" or "/llm-servers" or "/models" or
            "/mcp-servers" or "/mcp-playground" or "/todo-provider-profiles" or
            "/agent-mode-provider-profiles" or "/file-access-provider-profiles" or
            "/agent-skills-profiles" or "/rag-provider-profiles" or "/sandbox-profiles" or
            "/compaction-profiles" => ActivitySection.Settings,
            _ => ActivitySection.None
        };
    }

    internal static bool HasLocalNavigation(ActivitySection section) =>
        section is ActivitySection.Agents or ActivitySection.Knowledge or ActivitySection.Settings;
}
