using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;

namespace ChatClient.Api.Services.BuiltIn;

[McpServerToolType]
public sealed class BuiltInScheduledTasksMcpServerTools
{
    public static IBuiltInMcpServerDescriptor Descriptor { get; } = new BuiltInMcpServerDescriptor(
        Guid.Parse("da57c2ce-a0e3-48ae-bb47-fbf7adae66ba"),
        "built-in-scheduled-tasks", "Built-in Scheduled Tasks MCP Server",
        "Schedule messages to your own saved chat. Timers do not rewind context.",
        typeof(BuiltInScheduledTasksMcpServerTools));

    // Names are scoped to the calling chat. A repeat of the same request updates
    // the existing timer rather than proliferating timers across context rewinds.
    private static readonly SemaphoreSlim mutations = new(1, 1);

    [McpServerTool(Name = "schedule", UseStructuredContent = true)]
    [Description("Schedule a message to this same chat, once after delayMinutes or repeatedly at that interval. Same name updates the existing task. Finish this turn; do not wait inside the model call.")]
    public static Task<CallToolResult> ScheduleAsync(ChatManager manager, ChatSessionIdentity identity,
        IServiceProvider services, string name, string message, int delayMinutes, bool repeat = false,
        CancellationToken cancellationToken = default) => SafeAsync(async () =>
    {
        var chat = Caller(manager, identity);
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120 ||
            string.IsNullOrWhiteSpace(message) || message.Length > ScheduledAgentConfigurationValidation.MaximumPromptLength ||
            delayMinutes is < 1 or > 525600)
            throw new ArgumentException("Provide a short name, a message and a delay between 1 and 525600 minutes.");
        var savedChats = services.GetRequiredService<ISavedChatService>();
        if (!await savedChats.IsAutoSaveEnabledAsync(cancellationToken))
            throw new InvalidOperationException("Enable automatic chat saving before scheduling a wakeup.");
        var tasks = services.GetRequiredService<IScheduledTaskService>();
        var settings = await services.GetRequiredService<IUserSettingsService>().GetSettingsAsync(cancellationToken);
        var storageRoot = chat.Runtime.SavedStorageRoot ?? Path.GetFullPath(settings.SavedChats.StorageRoot);
        await mutations.WaitAsync(cancellationToken);
        try
        {
            var existing = (await tasks.GetAllAsync(cancellationToken)).Select(x => x.Definition)
                .FirstOrDefault(d => d.ChatDelivery?.ChatId == chat.Id &&
                    d.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            var definition = existing ?? new ScheduledTaskDefinition { Id = Guid.NewGuid() };
            definition.Name = name.Trim();
            definition.Enabled = true;
            definition.TimeZoneId = "UTC";
            definition.AgentExecution = null;
            definition.ChatDelivery = new(chat.Id, storageRoot, message.Trim(), chat.Title);
            definition.Schedule = repeat
                ? new() { Type = ScheduleType.Interval, IntervalValue = delayMinutes, IntervalUnit = ScheduleIntervalUnit.Minutes }
                : new() { Type = ScheduleType.Once, OnceAtUtc = services.GetRequiredService<TimeProvider>().GetUtcNow().AddMinutes(delayMinutes) };
            var saved = existing is null ? await tasks.CreateAsync(definition, cancellationToken)
                : await tasks.UpdateAsync(definition, cancellationToken);
            return new { taskId = saved.Id, saved.Name, saved.Enabled, repeat, delayMinutes };
        }
        finally { mutations.Release(); }
    });

    [McpServerTool(Name = "list_schedules", ReadOnly = true, UseStructuredContent = true)]
    [Description("List only schedules delivering into this chat, with next firing and last outcome.")]
    public static Task<CallToolResult> ListAsync(ChatManager manager, ChatSessionIdentity identity,
        IServiceProvider services, CancellationToken cancellationToken = default) => SafeAsync(async () =>
    {
        var chat = Caller(manager, identity);
        var tasks = await services.GetRequiredService<IScheduledTaskService>().GetAllAsync(cancellationToken);
        return new
        {
            tasks = tasks.Where(t => t.Definition.ChatDelivery?.ChatId == chat.Id).Select(t => new
            {
                taskId = t.Definition.Id,
                t.Definition.Name,
                t.Definition.Enabled,
                status = t.Status.ToString(),
                t.NextFireUtc,
                t.LastFiredUtc,
                prompt = t.Definition.ChatDelivery!.Prompt,
                lastResult = t.Definition.ChatRunHistory?.LastOrDefault()
            }).ToArray()
        };
    });

    [McpServerTool(Name = "cancel_schedule", UseStructuredContent = true)]
    [Description("Disable a schedule belonging to this chat. Keeps its journal; doesn't undo a completed delivery.")]
    public static Task<CallToolResult> CancelAsync(ChatManager manager, ChatSessionIdentity identity,
        IServiceProvider services, string taskId, CancellationToken cancellationToken = default) => SafeAsync(async () =>
    {
        var chat = Caller(manager, identity);
        if (!Guid.TryParse(taskId, out var id))
            throw new ArgumentException("Use a task ID from list_schedules.");
        var tasks = services.GetRequiredService<IScheduledTaskService>();
        await mutations.WaitAsync(cancellationToken);
        try
        {
            var current = (await tasks.GetAllAsync(cancellationToken)).Select(x => x.Definition)
                .FirstOrDefault(d => d.Id == id && d.ChatDelivery?.ChatId == chat.Id)
                ?? throw new InvalidOperationException("Schedule not found in this chat.");
            if (current.Enabled)
                await tasks.SetEnabledAsync(id, current.Revision, false, cancellationToken);
            return new { taskId = id, enabled = false };
        }
        finally { mutations.Release(); }
    });

    private static ManagedChatSession Caller(ChatManager manager, ChatSessionIdentity identity) =>
        identity.Id is Guid id && manager.GetSession(id) is { } chat && !chat.IsClosing &&
        chat.Runtime.IsDirectSavedAgent && chat.Runtime.IsAnswering
            ? chat : throw new InvalidOperationException("A running direct chat is required.");

    private static async Task<CallToolResult> SafeAsync(Func<Task<object>> action)
    {
        try
        {
            var result = await action();
            return new()
            {
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result) }],
                StructuredContent = JsonSerializer.SerializeToElement(result)
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            return new() { IsError = true, Content = [new TextContentBlock { Text = ex.Message }] };
        }
    }
}
