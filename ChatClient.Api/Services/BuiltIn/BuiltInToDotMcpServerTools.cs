using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services.ToDot;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace ChatClient.Api.Services.BuiltIn;

[McpServerToolType]
internal sealed class BuiltInToDotMcpServerTools
{
    public static IBuiltInMcpServerDescriptor Descriptor { get; } = new BuiltInMcpServerDescriptor(
        ToDotAgentDefinitions.McpServerId, ToDotAgentDefinitions.McpServerKey, ToDotAgentDefinitions.McpServerName,
        "Routes work among a ToDot's persistent child chats and delivers their results.", typeof(BuiltInToDotMcpServerTools));

    private static ManagedChatSession Root(ChatManager manager, ChatSessionIdentity identity)
    {
        var chat = manager.GetSession(BuiltInChatManagementMcpServerTools.RequireCaller(manager, identity))!;
        if (!chat.Runtime.IsToDotRoot || chat.Runtime.SavedStorageRoot is null)
            throw new ChatManagementException("ToDotRequired", "This tool requires a saved ToDot chat.");
        return chat;
    }

    private static ManagedChatSession Topic(ChatManager manager, ChatSessionIdentity identity)
    {
        var chat = manager.GetSession(BuiltInChatManagementMcpServerTools.RequireCaller(manager, identity))!;
        if (chat.ParentChatId is null || chat.Runtime.SavedStorageRoot is null || !chat.Runtime.IsToDotTopic)
            throw new ChatManagementException("TopicRequired", "This tool requires a saved child chat.");
        return chat;
    }

    [McpServerTool(Name = "list_topics", ReadOnly = true, UseStructuredContent = true)]
    [Description("Lists the ToDot's actual saved child chats, including closed topics. Pick the best title before delegating.")]
    public static Task<object> ListTopicsAsync(ChatManager manager, ChatSessionIdentity identity,
        ISavedChatRepository repository, CancellationToken cancellationToken = default,
        [Description("Optional title or routing description search when the catalog is large.")] string? query = null) =>
        BuiltInChatManagementMcpServerTools.SafeAsync(async () =>
        {
            var root = Root(manager, identity);
            var topics = (await repository.GetAllAsync(root.Runtime.SavedStorageRoot!, cancellationToken))
                .Where(t => t.ParentChatId == root.Id && (string.IsNullOrWhiteSpace(query) ||
                    t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    t.TopicDescription?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)).ToArray();
            return new
            {
                topics = topics.Take(64)
                .Select(t => new
                {
                    chatId = t.Id,
                    title = t.Title,
                    description = t.TopicDescription,
                    agentId = t.RuntimeReference?.Id,
                    agentName = t.AgentName,
                    status = manager.GetSession(t.Id)?.Status.ToString() ?? "Closed"
                }).ToArray(),
                hasMore = topics.Length > 64
            };
        });

    [McpServerTool(Name = "delegate_topic", UseStructuredContent = true)]
    [Description("Queues a request for the topic with this title (case-insensitive), creating a new topic if needed. For new work requiring specialist tools, choose an allowed agentId from the routing catalog; omit it for the default topic agent or to reuse the existing topic agent. Set recallMemory=true only for explicit memory recall. Returns immediately; ToDot receives the result automatically.")]
    public static Task<object> DelegateTopicAsync(ChatManager manager, ChatSessionIdentity identity,
        ISavedChatRepository repository, IAgentDefinitionCatalog catalog, IAgentSessionDefinitionResolver resolver,
        IUserSettingsService settings, ToDotTaskDispatcher dispatcher,
        [Description("Exact existing topic title, or a short title for a new subject.")] string topic,
        [Description("Self-contained task for the chosen agent: include exact project names, repository owner/name or URL, file references and all relevant constraints from the conversation. The latest human input is attached automatically, not earlier exchanges.")] string request,
        CancellationToken cancellationToken = default,
        [Description("True for an explicit request to search this topic's archived memories. Makes the topic call search_memories before answering when an archive is available. False for ordinary new work.")] bool recallMemory = false,
        [Description("Allowed saved agent ID from the routing catalog for a new topic. Existing topics retain their own agent; a different ID requires another topic title.")] string? agentId = null) =>
        BuiltInChatManagementMcpServerTools.SafeAsync(async () =>
        {
            var root = Root(manager, identity);
            var storage = root.Runtime.SavedStorageRoot!;
            topic = topic?.Trim() ?? "";
            if (topic.Length is 0 or > 120 || string.IsNullOrWhiteSpace(request) || request.Length > 24000)
                throw new ChatManagementException("InvalidTopic", "Provide a title up to 120 characters and a non-empty request up to 24000 characters.");
            // Preserve the actual human input as well as the coordinator's paraphrase.
            // Small models can omit essential names, numbers or constraints while routing.
            var input = root.Runtime.GetMessageSnapshot().LastOrDefault(m => m.Role == AppChatRole.User);
            var original = input is { AgentId: null, IsCanceled: false } ? input : null;
            if (original?.Content.Length > 24000)
                throw new ChatManagementException("RequestTooLong", "Split the request into smaller messages before delegating.");
            await dispatcher.RouteGate.WaitAsync(cancellationToken);
            try
            {
                var configuration = await settings.GetSettingsAsync(cancellationToken);
                if (!configuration.SavedChats.AutoSaveEnabled)
                    throw new ChatManagementException("SavedChatsRequired", "Enable Saved Chats autosave before delegating ToDot work.");
                var savedRoot = await repository.GetAsync(storage, root.Id, cancellationToken)
                    ?? throw new ChatManagementException("ToDotRequired", "This ToDot's saved chat was removed.");
                var outstanding = await ToDotTaskStore.ReadAsync(storage, cancellationToken, includeDelivered: false);
                if (outstanding.Count(t => t.ToDotChatId == root.Id && t.State is not ToDotTaskState.DeliveryFailed and not ToDotTaskState.Delivered) >= 64)
                    throw new ChatManagementException("TaskLimit", "Too many outstanding ToDot tasks; wait for existing work.");
                var existing = (await repository.GetAllAsync(storage, cancellationToken))
                    .Where(t => t.ParentChatId == root.Id && string.Equals(t.Title, topic, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (existing.Length > 1)
                    throw new ChatManagementException("AmbiguousTopic", "More than one child has this title; rename one in Chats.");
                var policy = savedRoot.Launch.Overrides.ToDotExecution ?? ToDotExecutionSettings.FromDefaults(configuration);
                string? agentName;
                string? assignedWorkspace;
                Guid id;
                if (existing.Length == 1)
                {
                    var saved = existing[0];
                    var document = await repository.GetAsync(storage, saved.Id, cancellationToken)
                        ?? throw new ChatManagementException("TopicUnavailable", "The saved topic no longer exists.");
                    await ToDotRoutingPolicy.ValidateSavedTopicAsync(policy, catalog, document, root.Id, agentId, cancellationToken);
                    agentName = document.Launch.AgentName;
                    assignedWorkspace = document.Launch.Overrides.WorkspacePath;
                    id = saved.Id;
                    topic = saved.Title;
                }
                else
                {
                    var currentStorage = Path.GetFullPath(configuration.SavedChats.StorageRoot);
                    if (!ChatSessionRuntimeBuilder.HaveEquivalentWorkspacePaths(storage, currentStorage))
                        throw new ChatManagementException("StorageChanged", "Restore the ToDot from the current Saved Chats directory before creating a new topic.");
                    var selected = ToDotRoutingPolicy.ChooseAgent(policy, agentId);
                    var descriptor = await catalog.FindAsync(ToDotRoutingPolicy.Reference(selected), cancellationToken)
                        ?? throw new ChatManagementException("AgentNotFound", "The selected saved agent was not found.");
                    var (workspace, sandbox) = ToDotRoutingPolicy.PrepareResources(policy, descriptor, toDotId: root.Id);
                    agentName = descriptor.Name;
                    assignedWorkspace = workspace;
                    var child = await BuiltInChatManagementMcpServerTools.CreateManagedChildAsync(manager, catalog, resolver,
                        settings, root.Id, selected.ToString("D"), topic, workspace, sandbox, cancellationToken, isToDotTopic: true, toDotExecution: policy);
                    id = child.Id;
                }
                if (original is not null && outstanding.FirstOrDefault(t => t.ToDotChatId == root.Id &&
                    t.TopicChatId == id && t.OriginalMessageId == original.Id && t.Request == request.Trim()) is { } accepted)
                    return new { taskId = accepted.Id, chatId = id, status = accepted.State.ToString(), agentName, workspacePath = assignedWorkspace };
                var task = new ToDotTask(Guid.NewGuid(), root.Id, id, topic, request.Trim(), DateTimeOffset.UtcNow,
                    OriginalMessageId: original?.Id, OriginalUserMessage: original?.Content, RecallMemory: recallMemory);
                await ToDotTaskStore.SaveAsync(storage, task, cancellationToken);
                return new { taskId = task.Id, chatId = id, status = "Queued", agentName, workspacePath = assignedWorkspace };
            }
            finally { dispatcher.RouteGate.Release(); }
        });

    [McpServerTool(Name = "answer_direct", ReadOnly = true, UseStructuredContent = true)]
    [Description("Choose for greetings, general coordination, clarification, or synthesis of already received results when no new topic work is needed. Then reply directly.")]
    public static Task<object> AnswerDirectAsync(ChatManager manager, ChatSessionIdentity identity) =>
        BuiltInChatManagementMcpServerTools.SafeAsync(() =>
        {
            Root(manager, identity);
            return Task.FromResult<object>(new { status = "DirectResponse" });
        });

    [McpServerTool(Name = ToDotAgentDefinitions.OutstandingTasksTool, ReadOnly = true, UseStructuredContent = true)]
    [Description("Lists outstanding and recent ToDot requests and their statuses. Failed deliveries retain the result here.")]
    public static Task<object> ListTasksAsync(ChatManager manager, ChatSessionIdentity identity,
        CancellationToken cancellationToken = default) =>
        BuiltInChatManagementMcpServerTools.SafeAsync(async () =>
        {
            var root = Root(manager, identity);
            var tasks = await ToDotTaskStore.ReadAsync(root.Runtime.SavedStorageRoot!, cancellationToken);
            var own = tasks.Where(t => t.ToDotChatId == root.Id).Reverse().ToArray();
            var active = own.Where(t => t.State != ToDotTaskState.Delivered).ToArray();
            return new
            {
                tasks = active.Take(64).Concat(own.Where(t => t.State == ToDotTaskState.Delivered).Take(8))
                .Select(t => new
                {
                    taskId = t.Id,
                    topic = t.Topic,
                    status = t.Canceled ? "Canceled" : t.State.ToString(),
                    result = t.State == ToDotTaskState.DeliveryFailed ? t.Result is { Length: > 4000 } ? t.Result[..4000] + "…" : t.Result : null,
                    error = t.Error
                }).ToArray(),
                hasMore = active.Length > 64
            };
        });

    [McpServerTool(Name = ToDotAgentDefinitions.CancelTaskTool, UseStructuredContent = true)]
    [Description("Cancels one queued or running task belonging to this ToDot. Use its taskId from list_todot_tasks. Does not close the topic, stop other tasks or undo completed effects. Wait for Canceled before saying it stopped.")]
    public static Task<object> CancelTaskAsync(ChatManager manager, ChatSessionIdentity identity,
        ToDotTaskDispatcher dispatcher, [Description("Task id returned by delegate_topic or list_todot_tasks.")] string taskId,
        CancellationToken cancellationToken = default) =>
        BuiltInChatManagementMcpServerTools.SafeAsync(async () =>
        {
            var root = Root(manager, identity);
            if (!Guid.TryParse(taskId, out var id) || id == Guid.Empty)
                throw new ChatManagementException("InvalidId", "taskId must be a GUID.");
            var status = await dispatcher.CancelTaskAsync(root.Runtime.SavedStorageRoot!, root.Id, id, cancellationToken);
            return new { taskId = id, status };
        });

    [McpServerTool(Name = "describe_topic", UseStructuredContent = true)]
    [Description("Updates the calling child chat's routing description (subject and current work); not its knowledge book.")]
    public static Task<object> DescribeTopicAsync(ChatManager manager, ChatSessionIdentity identity,
        ISavedChatRepository repository, [Description("Short routing description, at most 400 characters.")] string description,
        CancellationToken cancellationToken = default) =>
        BuiltInChatManagementMcpServerTools.SafeAsync(async () =>
        {
            var chat = Topic(manager, identity);
            if (string.IsNullOrWhiteSpace(description) || description.Length > 400)
                throw new ChatManagementException("InvalidDescription", "Use a nonempty description up to 400 characters.");
            await repository.UpdateAsync(chat.Runtime.SavedStorageRoot!, chat.Id, current =>
            {
                current.TopicDescription = description.Trim();
                return current;
            }, cancellationToken);
            return new { status = "Updated" };
        });

    [McpServerTool(Name = ToDotAgentDefinitions.ReportTool, UseStructuredContent = true)]
    [Description("Delivers a meaningful later update, for example from a scheduled external check. Normal delegated results are already delivered automatically.")]
    public static Task<object> ReportAsync(ChatManager manager, ChatSessionIdentity identity, ISavedChatService saved,
        [Description("Verified new information to tell the user.")] string report, CancellationToken cancellationToken = default) =>
        BuiltInChatManagementMcpServerTools.SafeAsync(async () =>
        {
            var chat = Topic(manager, identity);
            if (!await saved.IsAutoSaveEnabledAsync(cancellationToken))
                throw new ChatManagementException("SavedChatsRequired", "Enable Saved Chats autosave before reporting ToDot results.");
            var rootId = chat.ParentChatId!.Value;
            var root = await saved.GetAsync(chat.Runtime.SavedStorageRoot!, rootId, cancellationToken);
            if (!ToDotAgentDefinitions.IsToDot(root?.Launch.RuntimeReference?.Id))
                throw new ChatManagementException("ToDotRequired", "The parent must be a saved ToDot.");
            if (string.IsNullOrWhiteSpace(report) || report.Length > 24000)
                throw new ChatManagementException("InvalidReport", "Provide a nonempty report up to 24000 characters.");
            var task = new ToDotTask(Guid.NewGuid(), rootId, chat.Id, chat.Title, "Later topic update",
                DateTimeOffset.UtcNow, ToDotTaskState.Ready, Result: report.Trim());
            await ToDotTaskStore.SaveAsync(chat.Runtime.SavedStorageRoot!, task, cancellationToken);
            return new { taskId = task.Id, status = "Queued" };
        });
}
