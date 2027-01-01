using ChatClient.Api.Diagnostics;
using ChatClient.Api.Services;
using ChatClient.Api.Services.Dreaming;
using ChatClient.Api.Services.Sandbox;
using ChatClient.Api.Startup;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Domain.Models;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Agents.AI.Tools.Shell;
using Microsoft.Extensions.AI;

#pragma warning disable MAAI001

namespace ChatClient.Api.Client.Services.Agentic;

internal static class HarnessRuntimeAgentBuilder
{
    internal static AIAgent Create(
        IChatClient chatClient,
        AgentRunRequest request,
        LlmServerConfig server,
        AgenticToolSet toolSet,
        IKnowledgeSearchService knowledgeSearchService,
        bool hasConfiguredKnowledge,
        ResolvedRagConfiguration ragConfiguration,
        TodoProviderProfile? todoProfile,
        AgentModeProviderProfile? agentModeProfile,
        FileAccessProviderProfile? fileAccessProfile,
        SessionWorkspaceAgentFileStore? workspaceStore,
        AgentFileStore? fileMemoryStore,
        SessionSandboxShellExecutor? shellExecutor,
        ILoggerFactory loggerFactory,
        ResolvedCompactionStrategy? compaction,
        IRagRetrievalTraceSink? ragTraceSink,
        AgentSkillsSource? skillsSource,
        IReadOnlyList<AIAgent> backgroundAgents,
        bool isBackgroundAgent,
        DreamingChatContext? dreaming = null,
        DynamicToolSelector? toolSelector = null)
    {
        // Harness owns the function-invocation loop, session history and compaction.
        // The direct-chat service must not rebuild any of that state from its UI transcript.
        var agentOptions = BuildHarnessAgentOptions(
            request,
            toolSet,
            knowledgeSearchService,
            hasConfiguredKnowledge,
            ragConfiguration,
            todoProfile,
            agentModeProfile,
            fileAccessProfile,
            workspaceStore,
            fileMemoryStore,
            shellExecutor,
            loggerFactory,
            compaction,
            ragTraceSink,
            skillsSource,
            backgroundAgents,
            server.ServerType);
        var chatOptions = agentOptions.ChatOptions
            ?? throw new InvalidOperationException("Harness chat options were not initialized.");
        var registeredTools = chatOptions.Tools
            ?? throw new InvalidOperationException("Harness chat tools were not initialized.");

        if (dreaming is not null)
        {
            foreach (var tool in dreaming.Tools())
            {
                if (registeredTools.Any(t => t.Name == tool.Name))
                    throw new InvalidOperationException($"Tool name '{tool.Name}' is reserved by Dreaming.");
                registeredTools.Add(tool);
            }
        }

        if (fileAccessProfile is not null)
        {
            var scopeResolver = new ToolApprovalScopeResolver();
            var conflictingTool = registeredTools.FirstOrDefault(tool =>
                scopeResolver.IsFileAccessTool(tool.Name));
            if (conflictingTool is not null)
            {
                throw new InvalidOperationException(
                    $"Tool name '{conflictingTool.Name}' is reserved by File Access and cannot be registered by another tool.");
            }
        }

        if (shellExecutor is not null)
        {
            if (registeredTools.Any(tool =>
                    string.Equals(tool.Name, SandboxToolNames.RunShell, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"Tool name '{SandboxToolNames.RunShell}' is already registered for this agent.");
            }

            var shellFunction = CreateSandboxShellFunction(shellExecutor, request.RuntimeResources,
                request.Agent.AgentId, isBackgroundAgent);
            registeredTools.Add(shellFunction);
        }

        if (toolSelector is not null)
            new DynamicToolContextProvider(toolSelector, DynamicToolContextProvider.Candidates(toolSet)).Configure(agentOptions);

        ConfigureTodoCompletionLoop(agentOptions, request.Agent);

        ConfigureToolMode(chatOptions, toolSet, hasConfiguredKnowledge, ragConfiguration.SearchBehavior, shellExecutor);
        if (dreaming is not null)
            chatOptions.ToolMode = ChatToolMode.Auto;

        var approvalPolicy = request.RuntimeResources.ToolApprovalPolicy;
        if (approvalPolicy is not null)
        {
            agentOptions.ToolApprovalAgentOptions = new ToolApprovalAgentOptions
            {
                AutoApprovalRules =
                [
                    context => ValueTask.FromResult(request.RuntimeResources.IsHeadlessExecution
                        ? skillsSource is not null && (context.FunctionCallContent.Name is "load_skill" or "read_skill_resource")
                          || (request.RuntimeResources.ExecutionPolicy is { Mode: AgentExecutionMode.CliNonInteractive } cli &&
                              IsCliApprovedLocalTool(context.FunctionCallContent.Name, cli))
                        : approvalPolicy.IsApproved(context.FunctionCallContent.Name, request.Agent.AgentId))
                ]
            };
        }

        return chatClient.AsHarnessAgent(agentOptions);
    }

    internal static AIFunction CreateSandboxShellFunction(
        SessionSandboxShellExecutor shellExecutor,
        AgentSessionRuntimeResources resources,
        string runtimeAgentId,
        bool isBackgroundAgent)
    {
        var isApprovedCliShell = resources.ExecutionPolicy is { Mode: AgentExecutionMode.CliNonInteractive, AllowShell: true, AllowWrite: true };
        // Only the native shell is preapproved, not a name-based grant to another agent or MCP.
        if (isApprovedCliShell || (!resources.IsHeadlessExecution && resources.AutoApproveSandboxShellCommands))
            return shellExecutor.AsAIFunction(name: SandboxToolNames.RunShell, requireApproval: false);

        return isBackgroundAgent
            ? shellExecutor.AsCoordinatedAIFunction(
                resources.ToolApprovalCoordinator
                    ?? throw new InvalidOperationException("A tool approval coordinator is required for a shell-enabled Background Agent."),
                resources.ToolApprovalPolicy
                    ?? throw new InvalidOperationException("A tool approval policy is required for a shell-enabled Background Agent."),
                runtimeAgentId,
                resources.WorkspacePath
                    ?? throw new InvalidOperationException("A workspace directory is required for a shell-enabled Background Agent."),
                name: SandboxToolNames.RunShell)
            : shellExecutor.AsAIFunction(name: SandboxToolNames.RunShell, requireApproval: true);
    }

    internal static HarnessAgentOptions BuildHarnessAgentOptions(
        AgentRunRequest request,
        AgenticToolSet toolSet,
        IKnowledgeSearchService knowledgeSearchService,
        bool hasConfiguredKnowledge,
        ResolvedRagConfiguration ragConfiguration,
        TodoProviderProfile? todoProfile,
        AgentModeProviderProfile? agentModeProfile,
        FileAccessProviderProfile? fileAccessProfile,
        SessionWorkspaceAgentFileStore? workspaceStore,
        AgentFileStore? fileMemoryStore,
        SessionSandboxShellExecutor? shellExecutor,
        ILoggerFactory loggerFactory,
        ResolvedCompactionStrategy? compaction,
        IRagRetrievalTraceSink? ragTraceSink = null,
        AgentSkillsSource? skillsSource = null,
        IReadOnlyList<AIAgent>? backgroundAgents = null,
        ServerType? serverType = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(toolSet);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        var persistentMemory = (request.RuntimeResources.IsToDotTopic || request.Agent.Id == ToDotAgentDefinitions.TopicId) &&
            request.RuntimeResources.PersistentChatId is Guid chatId && fileMemoryStore is not null
            ? new FileMemoryProvider(fileMemoryStore,
                _ => new FileMemoryState { WorkingFolder = $"topics/{chatId:N}" })
            : null;
        var providers = BuildContextProviders(request, knowledgeSearchService, hasConfiguredKnowledge,
            ragConfiguration, loggerFactory, todoProfile, shellExecutor, ragTraceSink);
        if (persistentMemory is not null)
        {
            providers.Add(persistentMemory);
            providers.Add(new ToDotTopicContextProvider());
        }

        var chatOptions = AgentChatOptions.Create(request.ResolvedModel, request.Agent, serverType);
        chatOptions.Instructions = NormalizeOptionalText(request.Agent.Content);
        var workspaceInstructions = ToDotWorkspaceInstructions(request.RuntimeResources, workspaceStore);
        if (workspaceInstructions is not null)
            chatOptions.Instructions = string.Join("\n\n", chatOptions.Instructions, workspaceInstructions).Trim();
        chatOptions.Tools = toolSet.Tools.ToList();

        return new HarnessAgentOptions
        {
            DisableOpenTelemetry = false,
            OpenTelemetrySourceName = HarnessTelemetry.ActivitySourceName,
            Id = string.IsNullOrWhiteSpace(request.Agent.AgentId) ? null : request.Agent.AgentId.Trim(),
            Name = string.IsNullOrWhiteSpace(request.Agent.AgentName) ? null : request.Agent.AgentName.Trim(),
            Description = string.IsNullOrWhiteSpace(request.Agent.Summary) ? null : request.Agent.Summary.Trim(),
            BackgroundAgents = backgroundAgents is { Count: > 0 } ? backgroundAgents.ToList() : null,
            ChatOptions = chatOptions,
            DisableTodoProvider = true,
            DisableAgentModeProvider = agentModeProfile is null,
            AgentModeProviderOptions = agentModeProfile is null
                ? null
                : BuildAgentModeProviderOptions(agentModeProfile, request.RuntimeResources.IsToDotTopic && request.Agent.EnableShell),
            DisableWebSearch = true,
            DisableFileMemory = !request.Agent.EnableFileMemory || persistentMemory is not null,
            FileMemoryStore = fileMemoryStore,
            FileAccessStore = workspaceStore,
            FileAccessProviderOptions = fileAccessProfile is null ? null : BuildFileAccessProviderOptions(fileAccessProfile),
            DisableAgentSkillsProvider = skillsSource is null,
            AgentSkillsSource = skillsSource,
            ChatHistoryProvider = BuildChatHistoryProvider(compaction),
            AIContextProviders = providers,
            DisableCompaction = compaction is null,
            CompactionStrategy = compaction?.Strategy,
            MaxContextWindowTokens = compaction?.Budget.ContextWindowTokens,
            MaxOutputTokens = compaction?.Budget.MaxOutputTokens
        };
    }

    internal static void ConfigureTodoCompletionLoop(
        HarnessAgentOptions agentOptions,
        AgentExecutionSpec agent)
    {
        ArgumentNullException.ThrowIfNull(agentOptions);
        ArgumentNullException.ThrowIfNull(agent);

        if (!agent.ContinueUntilTodosComplete)
        {
            return;
        }

        agentOptions.LoopEvaluators =
        [
            new TodoCompletionLoopEvaluator(
                new TodoCompletionLoopEvaluatorOptions
                {
                    Modes = ["execute"]
                })
        ];
        agentOptions.LoopAgentOptions = new LoopAgentOptions
        {
            MaxIterations = agent.MaxTodoCompletionIterations,
            ExcludeOnBehalfOfMessages = true
        };
    }

    internal static FileAccessProviderOptions BuildFileAccessProviderOptions(FileAccessProviderProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new FileAccessProviderOptions
        {
            Instructions = NormalizeOptionalText(profile.Instructions),
            DisableWriteTools = profile.AccessMode == FileAccessMode.ReadOnly,
            DisableReadOnlyToolApproval = !profile.RequireReadApproval,
            DisableWriteToolApproval = !profile.RequireWriteApproval
        };
    }

    internal static List<AIContextProvider> BuildContextProviders(
        AgentRunRequest request,
        IKnowledgeSearchService knowledgeSearchService,
        bool hasConfiguredKnowledge,
        ResolvedRagConfiguration ragConfiguration,
        ILoggerFactory loggerFactory,
        TodoProviderProfile? todoProfile,
        SessionSandboxShellExecutor? shellExecutor = null,
        IRagRetrievalTraceSink? ragTraceSink = null)
    {
        List<AIContextProvider> providers = [];

        if (hasConfiguredKnowledge)
        {
            providers.Add(AgentRagContext.CreateRagProvider(
                request.Agent.KnowledgeStoreIds,
                knowledgeSearchService,
                ragConfiguration,
                loggerFactory,
                ragTraceSink));
        }

        if (todoProfile is not null)
        {
            providers.Add(new TodoProvider(BuildTodoProviderOptions(todoProfile)));
        }

        if (shellExecutor is not null)
        {
            // The executor always runs Bash in the Linux sandbox, even on a Windows host.
            providers.Add(new ShellEnvironmentProvider(shellExecutor, new ShellEnvironmentProviderOptions
            {
                OverrideFamily = ShellFamily.Posix,
                InstructionsFormatter = snapshot => ShellEnvironmentProvider.DefaultInstructionsFormatter(snapshot with { OSDescription = "a Linux sandbox" })
            }));
        }

        return providers;
    }

    internal static string? ToDotWorkspaceInstructions(AgentSessionRuntimeResources resources, SessionWorkspaceAgentFileStore? store)
    {
        if (!resources.IsToDotTopic || resources.WorkspacePath is null)
            return null;
        var sandbox = resources.Sandbox;
        var instructions = new List<string> { "## Assigned topic workspace (runtime configuration)" };
        if (sandbox is not null)
        {
            instructions.Add($"Shell workspace root: {sandbox.ContainerWorkspaceRootPath}; assigned working directory: {sandbox.ContainerWorkspacePath}. The shell starts in the assigned directory. Keep this topic's project there; use its absolute path if a previous command changed the current directory. These runtime paths override any standalone workspace or Docker path mentioned in the saved template.");
            if (sandbox.ContainerWorkspaceRootPath != sandbox.ContainerWorkspacePath)
                instructions.Add("The shared root also contains sibling topics. Access those folders only when the task requires it. The shell's OLLAMACHAT_WORKSPACE_ROOT and OLLAMACHAT_WORKING_DIRECTORY variables identify these stable paths.");
        }
        if (store is not null)
        {
            instructions.Add($"File Access working directory: {Path.GetFileName(store.WorkspacePath)}. Relative file names and an omitted directory address this topic's folder, independently of shell cd commands.");
            if (store.WorkspaceRootPath != store.WorkspacePath)
                instructions.Add("File Access uses the same shared workspace root. Use @workspace to list it and @workspace/<topic-folder>/<file> to address a sibling. Do not pass host paths or shell absolute paths.");
        }
        return instructions.Count > 1 ? string.Join("\n", instructions) : null;
    }

    internal static InMemoryChatHistoryProvider BuildChatHistoryProvider(
        ResolvedCompactionStrategy? compaction) => new(new InMemoryChatHistoryProviderOptions
        {
            StorageInputRequestMessageFilter = messages => messages.Where(ShouldStoreChatHistoryMessage),
            ChatReducer = compaction?.Strategy.AsChatReducer()
        });

    internal static bool ShouldStoreChatHistoryMessage(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var source = message.GetAgentRequestMessageSourceType();
        return source != AgentRequestMessageSourceType.AIContextProvider &&
               source != AgentRequestMessageSourceType.ChatHistory;
    }

    internal static void ConfigureToolMode(
        ChatOptions chatOptions,
        AgenticToolSet toolSet,
        bool hasConfiguredKnowledge,
        TextSearchProviderOptions.TextSearchBehavior ragSearchBehavior,
        SessionSandboxShellExecutor? shellExecutor)
    {
        ArgumentNullException.ThrowIfNull(chatOptions);
        ArgumentNullException.ThrowIfNull(toolSet);

        if (toolSet.HasTools || (hasConfiguredKnowledge && ragSearchBehavior == TextSearchProviderOptions.TextSearchBehavior.OnDemandFunctionCalling) || shellExecutor is not null)
        {
            chatOptions.AllowMultipleToolCalls = true;
            chatOptions.ToolMode = ChatToolMode.Auto;
        }
    }

    internal static TodoProviderOptions BuildTodoProviderOptions(TodoProviderProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var messageTemplate = NormalizeOptionalText(profile.TodoListMessageTemplate);
        return new TodoProviderOptions
        {
            Instructions = NormalizeOptionalText(profile.Instructions),
            SuppressTodoListMessage = profile.SuppressTodoListMessage,
            TodoListMessageBuilder = messageTemplate is null
                ? null
                : todos => messageTemplate.Replace("{todos}", FormatTodoList(todos))
        };
    }

    internal static AgentModeProviderOptions BuildAgentModeProviderOptions(AgentModeProviderProfile profile, bool delegatedSandboxTask = false)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return new AgentModeProviderOptions
        {
            Instructions = NormalizeOptionalText(profile.Instructions),
            Modes = profile.Modes
                .Select(mode => new AgentModeProviderOptions.AgentMode(mode.Name, mode.Instructions))
                .ToList(),
            DefaultMode = delegatedSandboxTask && profile.Id == ApplicationStartupExtensions.DemoAgentModeProviderProfileId &&
                profile.DefaultMode == "plan" && profile.Modes.Any(mode => mode.Name == "execute")
                ? "execute"
                : NormalizeOptionalText(profile.DefaultMode)
        };
    }

    private static string? NormalizeOptionalText(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string FormatTodoList(IReadOnlyList<TodoItem> todos)
    {
        return string.Join(
            Environment.NewLine,
            todos.Select(todo => $"- [{(todo.IsComplete ? 'x' : ' ')}] {todo.Title}" +
                                 (string.IsNullOrWhiteSpace(todo.Description) ? string.Empty : $": {todo.Description}")));
    }

    private static bool IsCliApprovedLocalTool(string functionName, AgentExecutionPolicy policy)
    {
        if (string.Equals(functionName, SandboxToolNames.RunShell, StringComparison.Ordinal))
            return policy.AllowShell && policy.AllowWrite;
        if (new ToolApprovalScopeResolver().IsFileAccessTool(functionName))
        {
            return functionName is "file_access_write" or "file_access_replace" or
                "file_access_replace_lines" or "file_access_delete"
                ? policy.AllowWrite
                : policy.AllowRead;
        }

        return false;
    }
}
