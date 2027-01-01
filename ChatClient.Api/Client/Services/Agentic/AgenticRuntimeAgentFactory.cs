using ChatClient.Application.Repositories;
using ChatClient.Api.Services;
using ChatClient.Api.Services.Sandbox;
using ChatClient.Api.Services.Rag;
using ChatClient.Api.Services.Dreaming;
using ChatClient.Api.Services.ToDot;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Domain.Models;
using Microsoft.Extensions.Options;
#pragma warning disable MAAI001
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Agents.AI.Tools.Shell;
#pragma warning restore MAAI001
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using ChatClient.Api.Diagnostics;
using ChatClient.Infrastructure.Constants;
using ChatClient.Infrastructure.Helpers;

#pragma warning disable MAAI001

namespace ChatClient.Api.Client.Services.Agentic;

internal sealed class HarnessAgentRuntimeDefinition(
    AIAgent agent,
    LlmServerConfig server,
    AgenticToolSet toolSet,
    bool supportsFunctionCalling,
    IReadOnlyList<string> availableModes,
    SessionWorkspaceAgentFileStore? fileAccessStore,
    FileAccessProviderProfile? fileAccessProfile,
    AgentFileStore? fileMemoryStore,
    AgentSessionCompactionViewModel? compaction,
    IReadOnlyList<AgentSessionSkillViewModel> skills,
    IReadOnlyList<string> skillDiagnostics,
    IReadOnlyList<AgentSessionBackgroundAgentViewModel> backgroundAgents,
    IRagRetrievalTraceSink? ragRetrievalTraceSink,
    SteeringDeliveryMonitor? steeringDeliveryMonitor,
    ContextMarkProjectionSource? contextMarkProjection,
    AgentRuntimeResources ownedResources,
    AgentExecutionSpec sourceSpec,
    DreamingChatContext? dreamingContext = null) : IDisposable
{
    public AIAgent Agent { get; } = agent;
    internal AgentExecutionSpec SourceSpec { get; } = sourceSpec.Clone();
    public LlmServerConfig Server { get; } = server;
    public AgenticToolSet ToolSet { get; } = toolSet;
    public bool SupportsFunctionCalling { get; } = supportsFunctionCalling;
    public IReadOnlyList<string> AvailableModes { get; } = availableModes;
    public SessionWorkspaceAgentFileStore? FileAccessStore { get; } = fileAccessStore;
    public FileAccessProviderProfile? FileAccessProfile { get; } = fileAccessProfile;
    public AgentFileStore? FileMemoryStore { get; } = fileMemoryStore;
    public AgentSessionCompactionViewModel? Compaction { get; } = compaction;
    public IReadOnlyList<AgentSessionSkillViewModel> Skills { get; } = skills;
    public IReadOnlyList<string> SkillDiagnostics { get; } = skillDiagnostics;
    public IReadOnlyList<AgentSessionBackgroundAgentViewModel> BackgroundAgents { get; } = backgroundAgents;
    public IRagRetrievalTraceSink? RagRetrievalTraceSink { get; } = ragRetrievalTraceSink;
    public SteeringDeliveryMonitor? SteeringDeliveryMonitor { get; } = steeringDeliveryMonitor;
    internal ContextMarkProjectionSource? ContextMarkProjection { get; } = contextMarkProjection;
    internal DreamingChatContext? DreamingContext { get; } = dreamingContext;

    public void Dispose() => ownedResources.Dispose();
}

public sealed class AgenticRuntimeAgentFactory(
    ILlmServerConfigService llmServerConfigService,
    ILlmChatClientFactory llmChatClientFactory,
    IModelCapabilityService modelCapabilityService,
    IAppToolCatalog appToolCatalog,
    IMcpUserInteractionService mcpUserInteractionService,
    IKnowledgeSearchService knowledgeSearchService,
    AgentRuntimeProfileResolver profileResolver,
    IOptions<AgenticToolInvocationPolicyOptions> toolPolicyOptions,
    ILogger<AgenticRuntimeAgentFactory> logger,
    ILoggerFactory loggerFactory,
    ICompactionStrategyResolver? compactionStrategyResolver = null,
    IAgentTemplateService? agentTemplateService = null,
    IConfiguration? configuration = null,
    ContextCaptureStore? contextCaptureStore = null,
    ILocalMarkdownPluginService? markdownPlugins = null,
    ISavedChatRepository? savedChatRepository = null,
    IUserSettingsService? toDotSettings = null,
    DreamingService? dreaming = null,
    ChatSessionIdentity? sessionIdentity = null,
    IAgentDefinitionCatalog? definitionCatalog = null,
    EmbeddedEmbeddingProviderPool? embeddingPool = null)
{
    internal static async Task<string> ReadToDotTopicCatalogAsync(ISavedChatRepository repository,
        IUserSettingsService settings, ChatSessionIdentity? identity, Guid toDotId, CancellationToken token,
        IAgentDefinitionCatalog? catalog = null)
    {
        var configuration = await settings.GetSettingsAsync(token);
        var storage = identity?.SavedAddress?.StorageRoot ?? configuration.SavedChats.StorageRoot;
        var owner = await repository.GetAsync(storage, toDotId, token);
        var policy = owner?.Launch.Overrides.ToDotExecution ?? ToDotExecutionSettings.FromDefaults(configuration);
        var topics = (await repository.GetAllAsync(storage, token))
            .Where(t => t.ParentChatId == toDotId).ToArray();
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            topics = topics.Take(32).Select(t => new
            {
                title = t.Title,
                description = t.TopicDescription,
                agentId = t.RuntimeReference?.Id,
                agentName = t.AgentName
            }),
            allowedAgents = catalog is null ? [] : await ToDotRoutingPolicy.DescribeAgentsAsync(policy, catalog, token),
            hasMore = topics.Length > 32
        });
    }

    internal async Task<HarnessAgentRuntimeDefinition> CreateAsync(
        AgentRunRequest request,
        bool requireFunctionCalling = false,
        bool includeBackgroundAgents = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resources = new AgentRuntimeResources(logger);
        try
        {

            var server = await llmServerConfigService.GetByIdAsync(request.ResolvedModel.ServerId);
            if (server is null)
            {
                throw new InvalidOperationException(
                    $"Configured LLM server '{request.ResolvedModel.ServerId}' was not found.");
            }

            var (todoProfile, agentModeProfile, fileAccessProfile, skillsProfile, ragProfile, compactionProfile, isCliExecution) =
                await profileResolver.ResolveAsync(request);
            if (compactionProfile is not null)
            {
                await (compactionStrategyResolver ?? throw new InvalidOperationException("Compaction strategy resolver is not configured."))
                    .PreflightAsync(compactionProfile, cancellationToken);
            }
            var baseChatClient = await llmChatClientFactory.CreateAsync(request.ResolvedModel, cancellationToken);
            var chatClient = resources.Own(contextCaptureStore is null
                ? baseChatClient
                : new ContextCaptureChatClient(baseChatClient, contextCaptureStore,
                    request.Agent.AgentName, request.Agent.AgentId.ToString(),
                    includeBackgroundAgents ? "main" : "background", request.ResolvedModel.ModelName));
            var steeringDeliveryMonitor = includeBackgroundAgents && !request.RuntimeResources.IsHeadlessExecution
                ? new SteeringDeliveryMonitor()
                : null;
            IChatClient rootChatClient = steeringDeliveryMonitor is null
                ? chatClient
                : new SteeringDeliveryChatClient(chatClient, steeringDeliveryMonitor);
            var markProjection = includeBackgroundAgents && !request.RuntimeResources.IsHeadlessExecution
                ? new ContextMarkProjectionSource() : null;
            if (markProjection is not null)
                rootChatClient = new ContextMarksChatClient(rootChatClient, markProjection);
            var compaction = compactionProfile is null
                ? null
                : await (compactionStrategyResolver ?? throw new InvalidOperationException("Compaction strategy resolver is not configured."))
                    .ResolveAsync(
                        compactionProfile,
                        request.ResolvedModel,
                        chatClient,
                        async (model, token) =>
                        {
                            var client = await llmChatClientFactory.CreateAsync(model, token);
                            return resources.Own(contextCaptureStore is null
                                ? client
                                : new ContextCaptureChatClient(client, contextCaptureStore,
                                    request.Agent.AgentName, request.Agent.AgentId.ToString(),
                                    "compaction", model.ModelName));
                        },
                        cancellationToken);
            if (compaction is not null)
            {
                logger.LogInformation("Resolved compaction policy for profile {ProfileName}: context={ContextWindowTokens}, output={MaxOutputTokens}, input={InputBudgetTokens}, policy={PolicySummary}, thresholds={AbsoluteThresholds}",
                    compactionProfile!.Name, compaction.Budget.ContextWindowTokens, compaction.Budget.MaxOutputTokens,
                    compaction.Budget.InputBudgetTokens, CompactionPolicySummary.FormatPolicy(compactionProfile),
                    CompactionPolicySummary.FormatAbsoluteThresholds(compactionProfile, compaction.Budget));
            }
            bool supportsFunctions = await modelCapabilityService.SupportsFunctionCallingAsync(
                request.ResolvedModel,
                cancellationToken);
            var backgroundAgentIds = NormalizeBackgroundAgentIds(request.Agent.BackgroundAgentIds, request.Agent.Id);
            if (includeBackgroundAgents && backgroundAgentIds.Count > 0 && !supportsFunctions)
            {
                throw new InvalidOperationException(
                    $"Model '{request.ResolvedModel.ModelName}' does not support function calling required by Background Agents.");
            }
            if (request.Agent.EnableFileMemory && !supportsFunctions)
            {
                throw new InvalidOperationException(
                    $"Model '{request.ResolvedModel.ModelName}' does not support function calling required by File Memory.");
            }
            var configuredKnowledgeStoreIds = request.Agent.KnowledgeStoreIds
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
            var hasConfiguredKnowledge = configuredKnowledgeStoreIds.Length > 0;
            var ragConfiguration = AgentRagContext.ResolveRagConfiguration(ragProfile, supportsFunctions);
            if (hasConfiguredKnowledge && ragProfile?.SearchMode == RagSearchMode.OnDemand && !supportsFunctions)
                throw new InvalidOperationException($"Model '{request.ResolvedModel.ModelName}' does not support function calling required by the selected RAG Provider profile '{ragProfile.Name}'.");
            var hasReadyKnowledge = hasConfiguredKnowledge &&
                                    await knowledgeSearchService.HasReadyContentAsync(configuredKnowledgeStoreIds, cancellationToken);

            if (!hasConfiguredKnowledge)
            {
                logger.LogInformation(
                    "Agent {AgentName}: RAG provider not configured because no Knowledge Stores are attached",
                    request.Agent.AgentName);
            }
            else
            {
                logger.LogInformation(
                    "Agent {AgentName}: RAG enabled, profile={ProfileName}, behavior={Behavior}, configuredStores={StoreCount}, ready={Ready}, maxResults={MaxResults}, threshold={Threshold}",
                    request.Agent.AgentName,
                    ragProfile?.Name ?? "built-in",
                    ragConfiguration.SearchBehavior,
                    configuredKnowledgeStoreIds.Length,
                    hasReadyKnowledge,
                    ragConfiguration.MaxResults,
                    ragConfiguration.UsesApplicationDefaultThreshold ? "application-default" : ragConfiguration.MinRelevanceScore?.ToString("0.00") ?? "none");
            }

            if (fileAccessProfile is not null && !supportsFunctions)
            {
                throw new InvalidOperationException(
                    $"Model '{request.ResolvedModel.ModelName}' does not support function calling required by File Access.");
            }

            if (request.Agent.EnableShell && !supportsFunctions)
            {
                throw new InvalidOperationException(
                    $"Model '{request.ResolvedModel.ModelName}' does not support function calling required by sandbox shell execution.");
            }

            var effectiveMcpBindings = McpServerSessionBindingMerger.Merge(
                request.Agent.McpServerBindings,
                request.Configuration.McpServerBindings);
            // Persisted session selections may contain the old exact stock set and override
            // the template binding. Upgrade only that set after merging both sources.
            if (request.Agent.Id == ToDotAgentDefinitions.ToDotId && !request.RuntimeResources.IsHeadlessExecution)
                ToDotRoutingPolicy.UpgradeStockRoutingBindings(effectiveMcpBindings);
            var toolRequestContext = new McpClientRequestContext(effectiveMcpBindings
                .Where(static binding => binding.SelectAllTools ||
                    binding.SelectedTools.Any(static name => !string.IsNullOrWhiteSpace(name)))
                .ToArray());
            // Old workflows can request qualified tools directly without bindings.
            // A session with neither selected bindings nor explicit functions must
            // not discover or start any registered MCP server.
            var usesExplicitFunctions = effectiveMcpBindings.Count == 0 &&
                request.Configuration.Functions.Any(static name => !string.IsNullOrWhiteSpace(name));
            IReadOnlyList<AppToolDescriptor> availableTools = supportsFunctions &&
                (toolRequestContext.HasBindings || usesExplicitFunctions)
                ? await appToolCatalog.ListToolsAsync(usesExplicitFunctions ? null : toolRequestContext, cancellationToken)
                : [];
            if (request.Agent.Id == ToDotAgentDefinitions.ToDotId && !request.RuntimeResources.IsHeadlessExecution)
                availableTools = availableTools.Where(ToDotRoutingChatClient.AllowsCoordinatorTool).ToArray();

            var requestedFunctions = ResolveRequestedFunctionNames(
                request.Configuration,
                effectiveMcpBindings,
                availableTools);

            if (!supportsFunctions && requestedFunctions.Count > 0)
            {
                if (requireFunctionCalling)
                {
                    throw new InvalidOperationException(
                        $"Model '{request.ResolvedModel.ModelName}' does not support function calling required by workflow agent '{request.Agent.AgentName}'.");
                }

                logger.LogInformation(
                    "Model {ModelName} for agent {AgentName} does not support function calling. Skipping {FunctionCount} configured tools.",
                    request.ResolvedModel.ModelName,
                    request.Agent.AgentName,
                    requestedFunctions.Count);
            }

            var toolSet = supportsFunctions
                ? AgenticToolSetBuilder.Build(
                    requestedFunctions,
                    availableTools,
                    NormalizeToolPolicy(toolPolicyOptions.Value),
                    mcpUserInteractionService,
                    logger,
                    request.RuntimeResources.IsHeadlessExecution)
                : AgenticToolSet.Empty;

            if (toolSet.HasTools)
            {
                logger.LogDebug(
                    "Registered {ToolCount} MCP tools for agent {AgentName}: [{ToolNames}]",
                    toolSet.Tools.Count,
                    request.Agent.AgentName,
                    string.Join(", ", toolSet.MetadataByName.Keys));
            }

            if (requestedFunctions.Count > 0 && !toolSet.HasTools)
            {
                logger.LogWarning(
                    "No MCP tools matched the configured function set for agent {AgentName}. Requested: [{RequestedFunctions}]",
                    request.Agent.AgentName,
                    string.Join(", ", requestedFunctions));
            }

            var workspacePath = request.RuntimeResources.WorkspacePath is null
                ? null
                : ValidateWorkspace(request.RuntimeResources.WorkspacePath);
            var skills = skillsProfile is null
                ? new AgentSkillsDiscoveryResult([], [], null)
                : await AgentSkillsDiscovery.DiscoverAsync(skillsProfile, workspacePath, logger, cancellationToken, markdownPlugins);
            if (skills.Source is not null)
                resources.Own(skills.Source);
            if (skills.Skills.Count > 0 && !supportsFunctions)
                throw new InvalidOperationException(
                    $"Model '{request.ResolvedModel.ModelName}' does not support function calling required by native Skills.");
            if (skillsProfile is not null)
                logger.LogInformation("Agent {AgentName}: skills enabled, profile={ProfileName}, loaded={LoadedCount}, ignored={IgnoredCount}", request.Agent.AgentName, skillsProfile.Name, skills.Skills.Count, skills.Diagnostics.Count);
            string? sharedWorkspaceRoot = null;
            if (workspacePath is not null && request.RuntimeResources.IsToDotTopic)
            {
                var sandbox = request.RuntimeResources.Sandbox;
                if (sandbox is not null && !ChatSessionRuntimeBuilder.HaveSameWorkspace(sandbox.WorkspaceRootPath, workspacePath))
                    sharedWorkspaceRoot = sandbox.WorkspaceRootPath;
                else if (sandbox is null && request.RuntimeResources.ToDotOwnerId is Guid owner &&
                    ToDotRoutingPolicy.IsSharedWorkspace(workspacePath, owner))
                {
                    var policy = request.RuntimeResources.ToDotExecution ??
                        ToDotExecutionSettings.FromDefaults(await (toDotSettings ?? throw new InvalidOperationException("ToDot settings are required.")).GetSettingsAsync(cancellationToken));
                    sharedWorkspaceRoot = ToDotRoutingPolicy.SharedWorkspaceRoot(
                        ToDotRoutingPolicy.WorkspacesRoot(policy.WorkspacesRoot, create: false), owner, create: false);
                    ToDotRoutingPolicy.ValidateExistingWorkspace(sharedWorkspaceRoot, workspacePath);
                }
            }
            var workspaceStore = fileAccessProfile is null
                ? null
                : new SessionWorkspaceAgentFileStore(
                    workspacePath ?? throw new InvalidOperationException("A workspace directory is required for File Access."),
                    strictWorkspaceBoundary: isCliExecution || request.RuntimeResources.IsToDotTopic,
                    sharedRoot: sharedWorkspaceRoot);
            if (workspaceStore is not null)
                request.RuntimeResources.ToolApprovalPolicy?.SetWorkspace(workspaceStore.WorkspaceRootPath);
            var memoryRoot = request.Agent.EnableFileMemory
                ? StoragePathResolver.ResolveUserPath(
                    configuration ?? throw new InvalidOperationException("Application configuration is required for File Memory."),
                    configuration?["AgentFileMemory:RootPath"],
                    FilePathConstants.DefaultAgentFileMemoryDirectory)
                : null;
            var memoryPath = memoryRoot is not null && isCliExecution
                ? Path.Combine(memoryRoot, "cli",
                    request.RuntimeResources.RootExecutionId ??
                        throw new InvalidOperationException("CLI File Memory requires a root execution id."),
                    request.Agent.Id.ToString("N"))
                : memoryRoot;
            var fileMemoryStore = memoryPath is null ? null : new FileSystemAgentFileStore(memoryPath);
            SessionSandboxShellExecutor? shellExecutor = null;
            if (request.Agent.EnableShell)
            {
                var sandbox = request.RuntimeResources.Sandbox;
                if (sandbox is null)
                {
                    throw new InvalidOperationException("A sandbox session is required for shell-enabled agents.");
                }

                if (workspacePath is null)
                {
                    throw new InvalidOperationException("A workspace directory is required for shell-enabled agents.");
                }

                if (!string.Equals(sandbox.WorkspacePath, workspacePath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("The sandbox workspace must match the session workspace.");
                }

                shellExecutor = new SessionSandboxShellExecutor(sandbox);
            }
            var ragTraceSink = hasConfiguredKnowledge ? new RagRetrievalTraceBuffer() : null;
            var backgroundDefinitions = includeBackgroundAgents
                ? await BuildBackgroundAgentsAsync(request, backgroundAgentIds, cancellationToken)
                : [];
            foreach (var backgroundDefinition in backgroundDefinitions)
            {
                resources.Own(backgroundDefinition);
            }

            if (request.Agent.Id == ToDotAgentDefinitions.ToDotId && !request.RuntimeResources.IsHeadlessExecution)
                rootChatClient = new ToDotRoutingChatClient(rootChatClient, async token =>
                {
                    if (savedChatRepository is null || toDotSettings is null ||
                        request.RuntimeResources.PersistentChatId is not Guid toDotId)
                        return null;
                    try
                    {
                        return await ReadToDotTopicCatalogAsync(savedChatRepository, toDotSettings, sessionIdentity, toDotId, token, definitionCatalog);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "ToDot topic catalog projection was unavailable.");
                        return null;
                    }
                });

            DreamingChatContext? dreamingContext = null;
            if (supportsFunctions && dreaming is not null && markProjection is not null &&
                request.RuntimeResources.PersistentChatId is Guid dreamingChatId &&
                await dreaming.IsEnabledAsync(cancellationToken))
            {
                dreamingContext = new DreamingChatContext(dreaming, dreamingChatId, markProjection);
                rootChatClient = new DreamingChatClient(rootChatClient, dreamingContext);
            }

            if (fileMemoryStore is not null && !request.RuntimeResources.IsHeadlessExecution &&
                (request.RuntimeResources.IsToDotTopic || request.Agent.Id == ToDotAgentDefinitions.TopicId))
                rootChatClient = new ToDotTopicContextChatClient(rootChatClient);

            DynamicToolSelector? toolSelector = null;
            if (request.Agent.EnableDynamicToolSelection && DynamicToolContextProvider.Candidates(toolSet) is { Length: > DynamicToolContextProvider.InitialLimit } candidates)
            {
                toolSelector = new DynamicToolSelector(candidates,
                    DynamicToolSelector.EmbeddedProvider(embeddingPool ?? throw new InvalidOperationException("Local embedding provider is unavailable."),
                        request.Agent.DynamicToolEmbeddingModel), logger);
                resources.Own(toolSelector);
            }

            var runtimeAgent = HarnessRuntimeAgentBuilder.Create(
                rootChatClient, request, server, toolSet, knowledgeSearchService, hasConfiguredKnowledge,
                ragConfiguration, todoProfile, agentModeProfile, fileAccessProfile,
                workspaceStore, fileMemoryStore, shellExecutor, loggerFactory, compaction, ragTraceSink, skills.Source,
                backgroundDefinitions.Select(static definition => definition.Agent).ToList(),
                isBackgroundAgent: !includeBackgroundAgents, dreaming: dreamingContext, toolSelector: toolSelector);
            return new HarnessAgentRuntimeDefinition(
                runtimeAgent,
                server,
                toolSet,
                supportsFunctions,
                GetEffectiveModeNames(agentModeProfile),
                workspaceStore,
                fileAccessProfile,
                fileMemoryStore,
                compaction is null ? null : new AgentSessionCompactionViewModel(
                    compactionProfile!.Name,
                    compaction.Budget.InputBudgetTokens,
                    CompactionPolicySummary.FormatPolicy(compactionProfile)),
                skills.Skills.Select(x => new AgentSessionSkillViewModel(x.Name, x.Description, x.SourcePath, x.SourceKind, x.PluginName)).ToList(),
                skills.Diagnostics,
                backgroundDefinitions.Select(definition => new AgentSessionBackgroundAgentViewModel(
                    definition.Agent.Name ?? string.Empty,
                    definition.Agent.Description ?? string.Empty,
                    null)).ToList(),
                ragTraceSink,
                steeringDeliveryMonitor,
                markProjection,
                resources,
                request.Agent,
                dreamingContext);
        }
        catch
        {
            resources.Dispose();
            throw;
        }
    }

    private async Task<IReadOnlyList<HarnessAgentRuntimeDefinition>> BuildBackgroundAgentsAsync(
        AgentRunRequest parentRequest,
        IReadOnlyList<Guid> backgroundAgentIds,
        CancellationToken cancellationToken)
    {
        if (backgroundAgentIds.Count == 0)
        {
            logger.LogInformation("Agent {AgentName}: Background Agents disabled/not configured", parentRequest.Agent.AgentName);
            return [];
        }

        var service = agentTemplateService ?? throw new InvalidOperationException(
            "Saved agent service is not configured for Background Agents.");
        var templates = new List<AgentTemplateDefinition>(backgroundAgentIds.Count);
        foreach (var backgroundAgentId in backgroundAgentIds)
        {
            templates.Add(await service.GetByIdAsync(backgroundAgentId)
                ?? throw new InvalidOperationException(
                    $"Background agent '{backgroundAgentId}' configured for agent '{parentRequest.Agent.AgentName}' was not found."));
        }

        ValidateBackgroundAgentNames(parentRequest.Agent.AgentName, templates);

        var definitions = new List<HarnessAgentRuntimeDefinition>(backgroundAgentIds.Count);
        try
        {
            foreach (var template in templates)
            {
                var model = ResolveBackgroundModel(template, parentRequest.ResolvedModel);
                var childRequest = new AgentRunRequest
                {
                    Agent = AgentExecutionSpecFactory.FromTemplate(template, model),
                    ResolvedModel = model,
                    Configuration = parentRequest.Configuration,
                    Conversation = [],
                    UserMessage = string.Empty,
                    RuntimeResources = parentRequest.RuntimeResources
                };
                definitions.Add(await CreateAsync(
                    childRequest,
                    includeBackgroundAgents: false,
                    cancellationToken: cancellationToken));
            }

            logger.LogInformation("Agent {AgentName}: Background Agents enabled, count={BackgroundAgentCount}",
                parentRequest.Agent.AgentName, definitions.Count);
            logger.LogDebug("Agent {AgentName}: Background Agents: {BackgroundAgents}",
                parentRequest.Agent.AgentName,
                string.Join(", ", definitions.Select(definition => $"{definition.Agent.Name} ({definition.Agent.Id})")));
            return definitions;
        }
        catch
        {
            foreach (var definition in definitions)
            {
                definition.Dispose();
            }

            throw;
        }
    }

    private static void ValidateBackgroundAgentNames(
        string parentAgentName,
        IReadOnlyCollection<AgentTemplateDefinition> templates)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var template in templates)
        {
            var name = template.AgentName?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                throw new InvalidOperationException(
                    $"Background Agents configured for '{parentAgentName}' must have non-empty names.");
            }

            if (!names.Add(name))
            {
                throw new InvalidOperationException(
                    $"Background Agents configured for '{parentAgentName}' must have unique names. Duplicate name: '{name}'.");
            }
        }
    }

    private static IReadOnlyList<Guid> NormalizeBackgroundAgentIds(IEnumerable<Guid>? ids, Guid parentId) =>
        (ids ?? [])
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Select(id => id == parentId
                ? throw new InvalidOperationException("An agent cannot be configured as its own Background Agent.")
                : id)
            .ToList();

    private static ServerModel ResolveBackgroundModel(AgentTemplateDefinition template, ServerModel parentModel)
    {
        if (template.LlmId is Guid serverId && serverId != Guid.Empty && !string.IsNullOrWhiteSpace(template.ModelName))
        {
            return new ServerModel(serverId, template.ModelName.Trim());
        }

        return parentModel;
    }

    private static string ValidateWorkspace(string? workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace))
            throw new InvalidOperationException("A workspace directory is required for File Access.");
        var normalized = Path.GetFullPath(workspace);
        if (!Directory.Exists(normalized))
            throw new InvalidOperationException($"Workspace directory does not exist: {normalized}");
        return normalized;
    }

    private static IReadOnlyList<string> GetEffectiveModeNames(AgentModeProviderProfile? profile)
    {
        if (profile is null)
        {
            return [];
        }

        return profile.Modes.Count == 0
            ? ["plan", "execute"]
            : profile.Modes.Select(static mode => mode.Name).ToList();
    }

    internal static IReadOnlyList<string> ResolveRequestedFunctionNames(
        AppChatConfiguration configuration,
        IReadOnlyCollection<McpServerSessionBinding> effectiveMcpBindings,
        IReadOnlyCollection<AppToolDescriptor> availableTools)
    {
        HashSet<string> requested = new(StringComparer.OrdinalIgnoreCase);

        foreach (var function in configuration.Functions)
        {
            if (string.IsNullOrWhiteSpace(function))
            {
                continue;
            }

            var name = function.Trim();
            requested.Add(name);
            // Old workflows may select the built-in server by a qualified (or short)
            // function name rather than by an MCP binding. Resolve only the equivalent
            // ToDot tool, never an unrelated server's newly named function.
            var separator = name.LastIndexOf(':');
            var shortName = separator < 0 ? name : name[(separator + 1)..];
            var currentName = ToDotAgentDefinitions.CurrentToolName(shortName);
            foreach (var tool in availableTools.Where(t =>
                         string.Equals(t.BaseServerName, ToDotAgentDefinitions.McpServerName, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(t.ToolName, currentName, StringComparison.OrdinalIgnoreCase)))
            {
                if (separator < 0)
                {
                    if (!string.Equals(shortName, currentName, StringComparison.OrdinalIgnoreCase))
                        requested.Add(tool.QualifiedName);
                    continue;
                }

                var qualifier = name[..separator];
                var toolSeparator = tool.QualifiedName.LastIndexOf(':');
                if (string.Equals(qualifier, "Built-in Dot", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(qualifier, "built-in-dot", StringComparison.OrdinalIgnoreCase) ||
                    (toolSeparator >= 0 && string.Equals(qualifier, tool.QualifiedName[..toolSeparator], StringComparison.OrdinalIgnoreCase)))
                    requested.Add(tool.QualifiedName);
            }
        }

        foreach (var function in McpBindingToolSelectionResolver.ResolveQualifiedToolNames(
                     effectiveMcpBindings,
                     availableTools))
        {
            requested.Add(function);
        }

        return requested.ToList();
    }

    internal static AgenticToolInvocationPolicyOptions NormalizeToolPolicy(AgenticToolInvocationPolicyOptions? policy)
    {
        policy ??= new AgenticToolInvocationPolicyOptions();

        return new AgenticToolInvocationPolicyOptions
        {
            TimeoutSeconds = Math.Max(0, policy.TimeoutSeconds),
            InteractiveTimeoutSeconds = Math.Max(
                Math.Max(0, policy.TimeoutSeconds),
                policy.InteractiveTimeoutSeconds),
            MaxRetries = Math.Max(0, policy.MaxRetries),
            RetryDelayMs = Math.Max(0, policy.RetryDelayMs)
        };
    }
}

#pragma warning restore MAAI001
