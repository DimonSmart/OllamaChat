using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;

namespace ChatClient.Api.Services.BuiltIn;

[McpServerToolType]
public sealed class BuiltInChatManagementMcpServerTools
{
    public static IBuiltInMcpServerDescriptor Descriptor { get; } = new BuiltInMcpServerDescriptor(
        id: Guid.Parse("8e5a0e3c-f4ae-4a1f-8fdb-5a4f0e2f5c1a"),
        key: "built-in-chat-management",
        name: "Built-in Chat Management MCP Server",
        description: "Creates and manages other open OllamaChat chats. The calling chat identity is supplied by the application, not by the model.",
        toolType: typeof(BuiltInChatManagementMcpServerTools));

    [McpServerTool(Name = "list_agents", ReadOnly = true, UseStructuredContent = true)]
    [Description("Lists saved agents that can be used to create another chat and the launch settings they may require.")]
    public static Task<object> ListAgentsAsync(
        ChatManager manager,
        IAgentDefinitionCatalog catalog,
        ChatSessionIdentity identity,
        CancellationToken cancellationToken = default) =>
        SafeAsync(async () =>
        {
            RequireCaller(manager, identity);
            var definitions = await catalog.GetAllAsync(cancellationToken);
            return new
            {
                agents = definitions
                    .Where(static item => item.Reference.Kind == AgentDefinitionKind.SavedAgent)
                    .Select(static item => new
                    {
                        agentId = item.Reference.Id,
                        name = item.Name,
                        description = item.Description,
                        configuredServerId = item.ConfiguredModel.ServerId,
                        configuredModel = item.ConfiguredModel.ModelName,
                        workspaceRequired = item.LaunchCapabilities.SupportsWorkspace,
                        sandboxProfileRequired = item.LaunchCapabilities.SupportsSandboxProfile,
                        mcpServerCount = item.DefaultMcpServerBindings.Count
                    })
                    .ToArray()
            };
        });

    [McpServerTool(Name = "list_chats", ReadOnly = true, UseStructuredContent = true)]
    [Description("Lists open chats in this OllamaChat instance.")]
    public static Task<object> ListChatsAsync(
        ChatManager manager,
        ChatSessionIdentity identity) =>
        SafeAsync(() =>
        {
            var callerId = RequireCaller(manager, identity);
            return Task.FromResult<object>(new
            {
                chats = manager.GetSessions()
                    .Where(static session => !session.IsClosing)
                    .Select(session =>
                    {
                        var snapshot = manager.GetManagedChatSnapshot(session.Id)!;
                        return new
                        {
                            chatId = snapshot.ChatId,
                            title = snapshot.Title,
                            parentChatId = snapshot.ParentChatId,
                            status = snapshot.Status.ToString(),
                            runStatus = snapshot.RunStatus?.ToString(),
                            isSelf = snapshot.ChatId == callerId
                        };
                    })
                    .ToArray()
            });
        });

    [McpServerTool(Name = "create_chat", UseStructuredContent = true)]
    [Description("Creates an idle chat from a saved agent. It does not send a message or start generation.")]
    public static Task<object> CreateChatAsync(
        ChatManager manager,
        IAgentDefinitionCatalog catalog,
        IAgentSessionDefinitionResolver resolver,
        IUserSettingsService settingsService,
        ChatSessionIdentity identity,
        [Description("Saved agent id from list_agents.")] string agentId,
        [Description("Optional display title for the new chat.")] string? title = null,
        [Description("Workspace path when the target agent requires one.")] string? workspacePath = null,
        [Description("Sandbox profile id when the target agent requires one.")] string? sandboxProfileId = null,
        CancellationToken cancellationToken = default) =>
        SafeAsync(async () =>
        {
            var callerId = RequireCaller(manager, identity);
            var session = await CreateManagedChildAsync(manager, catalog, resolver, settingsService,
                callerId, agentId, title, workspacePath, sandboxProfileId, cancellationToken);
            return new { chatId = session.Id, parentChatId = session.ParentChatId };
        });

    internal static async Task<ManagedChatSession> CreateManagedChildAsync(
        ChatManager manager, IAgentDefinitionCatalog catalog, IAgentSessionDefinitionResolver resolver,
        IUserSettingsService settingsService, Guid callerId, string agentId, string? title,
        string? workspacePath, string? sandboxProfileId, CancellationToken cancellationToken, bool isToDotTopic = false,
        ToDotExecutionSettings? toDotExecution = null)
    {
        var reference = new AgentDefinitionReference(AgentDefinitionKind.SavedAgent, agentId?.Trim() ?? string.Empty);
        var descriptor = await catalog.FindAsync(reference, cancellationToken)
            ?? throw new ChatManagementException("AgentNotFound", "The requested saved agent was not found.");

        Guid? requestedSandbox = null;
        if (!string.IsNullOrWhiteSpace(sandboxProfileId))
        {
            if (!Guid.TryParse(sandboxProfileId, out var parsedSandbox))
                throw new ChatManagementException("InvalidSandboxProfileId", "sandboxProfileId must be a GUID.");
            requestedSandbox = parsedSandbox;
        }

        var overrides = new AgentSessionOverrides
        {
            McpServerBindings = descriptor.LaunchCapabilities.SupportsMcpBindingOverrides
                ? descriptor.DefaultMcpServerBindings.Select(static binding => binding.Clone()).ToArray()
                : null,
            WorkspacePath = descriptor.LaunchCapabilities.SupportsWorkspace && !string.IsNullOrWhiteSpace(workspacePath)
                ? workspacePath.Trim()
                : null,
            SandboxProfileId = descriptor.LaunchCapabilities.SupportsSandboxProfile
                ? (isToDotTopic ? requestedSandbox : requestedSandbox ?? descriptor.ConfiguredSandboxProfileId)
                : null,
            IsToDotTopic = isToDotTopic,
            ToDotExecution = toDotExecution?.Snapshot()
        }.Snapshot();

        var settings = await settingsService.GetSettingsAsync(cancellationToken);
        var selection = AgentSessionDefinitionResolver.SelectChildModel(
            descriptor.ConfiguredModel, manager.GetSession(callerId)?.Runtime.ActiveSession?.Model, settings.DefaultModel);
        var resolved = await resolver.ResolveAsync(reference, new AgentSessionDefinitionRequest
        {
            UiModelSelection = selection,
            UseCompleteModelSelection = true,
            Inputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            Overrides = overrides
        }, cancellationToken);

        if (!resolved.Validation.CanLaunch)
            throw new ChatManagementException(
                "LaunchValidation",
                string.Join(" ", resolved.Validation.Problems.Select(static problem => problem.Message)));

        var request = new ChatEngineSessionStartRequest
        {
            Configuration = new AppChatConfiguration(resolved.DefaultModel?.ModelName ?? string.Empty, []),
            Agents = [],
            RuntimeParticipant = resolved.PresentationParticipant,
            RuntimeReference = resolved.RuntimeReference,
            RuntimeDefaultModel = resolved.DefaultModel,
            LaunchBehavior = resolved.Descriptor.LaunchBehavior,
            RuntimeInputs = resolved.Inputs,
            Overrides = overrides
        };

        return await manager.CreateAsync(
            request,
            cancellationToken: cancellationToken,
            title: title,
            parentChatId: callerId);
    }

    [McpServerTool(Name = "send_message", UseStructuredContent = true)]
    [Description("Atomically sends a message to another idle chat and starts its processing. Returns immediately with a run id.")]
    public static Task<object> SendMessageAsync(
        ChatManager manager,
        ChatSessionIdentity identity,
        [Description("Target chat id from list_chats or create_chat.")] string chatId,
        [Description("Message for the target chat.")] string message) =>
        SafeAsync(() =>
        {
            var callerId = RequireCaller(manager, identity);
            var targetId = ParseId(chatId, "chatId");
            var started = manager.StartMessageRun(callerId, targetId, message);
            return Task.FromResult<object>(started.Status switch
            {
                ChatRunStartStatus.Accepted => new
                {
                    status = ManagedChatRunStatus.Running.ToString(),
                    runId = started.RunId
                },
                ChatRunStartStatus.Busy => new { status = "Busy", runId = (Guid?)null },
                _ => throw new ChatManagementException("ChatNotFound", "The requested chat is not open.")
            });
        });

    [McpServerTool(Name = "get_chat_status", ReadOnly = true, UseStructuredContent = true)]
    [Description("Returns the current state of an open chat.")]
    public static Task<object> GetChatStatusAsync(
        ChatManager manager,
        ChatSessionIdentity identity,
        [Description("Chat id.")] string chatId) =>
        SafeAsync(() =>
        {
            RequireCaller(manager, identity);
            var id = ParseId(chatId, "chatId");
            var snapshot = manager.GetManagedChatSnapshot(id)
                ?? throw new ChatManagementException("ChatNotFound", "The requested chat is not open.");
            return Task.FromResult<object>(new
            {
                chatId = snapshot.ChatId,
                title = snapshot.Title,
                parentChatId = snapshot.ParentChatId,
                status = snapshot.Status.ToString(),
                runStatus = snapshot.RunStatus?.ToString()
            });
        });

    [McpServerTool(Name = "get_chat_messages", ReadOnly = true, UseStructuredContent = true)]
    [Description("Returns a bounded tail of stable messages from an open chat.")]
    public static Task<object> GetChatMessagesAsync(
        ChatManager manager,
        ChatSessionIdentity identity,
        [Description("Chat id.")] string chatId,
        [Description("Number of recent messages to return, 1-20.")] int limit = 10) =>
        SafeAsync(() =>
        {
            RequireCaller(manager, identity);
            var id = ParseId(chatId, "chatId");
            var messages = manager.GetManagedChatMessages(id, limit)
                ?? throw new ChatManagementException("ChatNotFound", "The requested chat is not open.");
            return Task.FromResult<object>(new { chatId = id, messages });
        });

    [McpServerTool(Name = "wait_for_response", UseStructuredContent = true)]
    [Description("Waits for one specific run. Set waitForCompletion=true when coordinating another agent: wait for a terminal state, excluding human input pauses from the active timeout. Waiting never cancels the target run.")]
    public static Task<object> WaitForResponseAsync(
        ChatManager manager,
        ChatSessionIdentity identity,
        [Description("Run id returned by send_message.")] string runId,
        [Description("Active wait budget in seconds, capped at 60.")] int timeoutSeconds = 30,
        CancellationToken cancellationToken = default,
        [Description("Wait through human input pauses until the target finishes.")] bool waitForCompletion = false) =>
        SafeAsync(async () =>
        {
            var callerId = RequireCaller(manager, identity);
            var result = await manager.WaitForManagedRunAsync(
                callerId,
                ParseId(runId, "runId"),
                timeoutSeconds,
                cancellationToken,
                waitForCompletion);
            return new
            {
                runId = result.Run.RunId,
                chatId = result.Run.ChatId,
                status = result.Run.Status.ToString(),
                result = result.Run.Result,
                error = result.Run.Error,
                timedOut = result.TimedOut
            };
        });

    [McpServerTool(Name = "cancel_run", UseStructuredContent = true)]
    [Description("Cancels one specific run in another chat.")]
    public static Task<object> CancelRunAsync(
        ChatManager manager,
        ChatSessionIdentity identity,
        [Description("Run id returned by send_message.")] string runId) =>
        SafeAsync(async () =>
        {
            var callerId = RequireCaller(manager, identity);
            var run = await manager.CancelManagedRunAsync(callerId, ParseId(runId, "runId"));
            return new
            {
                runId = run.RunId,
                chatId = run.ChatId,
                status = run.Status.ToString()
            };
        });

    [McpServerTool(Name = "close_chat", UseStructuredContent = true)]
    [Description("Closes an idle chat without deleting saved history. Stop a running chat first.")]
    public static Task<object> CloseChatAsync(
        ChatManager manager,
        ChatSessionIdentity identity,
        [Description("Chat id to close.")] string chatId) =>
        SafeAsync(async () =>
        {
            var callerId = RequireCaller(manager, identity);
            var targetId = ParseId(chatId, "chatId");
            await manager.CloseManagedChatAsync(callerId, targetId);
            return new { chatId = targetId, closed = true };
        });

    internal static Guid RequireCaller(ChatManager manager, ChatSessionIdentity identity)
    {
        if (identity.Id is not Guid callerId || manager.GetSession(callerId) is null)
            throw new ChatManagementException(
                "CallerUnavailable",
                "Chat Management can only be used from an open chat that explicitly connected this MCP server.");
        return callerId;
    }

    private static Guid ParseId(string? value, string name)
    {
        if (!Guid.TryParse(value, out var id))
            throw new ChatManagementException("InvalidId", $"{name} must be a GUID.");
        return id;
    }

    internal static async Task<object> SafeAsync(Func<Task<object>> action)
    {
        try
        {
            return await action();
        }
        catch (ChatManagementException ex)
        {
            return Error(ex.Code, ex.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return Error("OperationFailed", "Chat management operation failed.");
        }
    }

    private static CallToolResult Error(string code, string message) =>
        new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = message }],
            StructuredContent = JsonSerializer.SerializeToElement(new { code, message })
        };
}
