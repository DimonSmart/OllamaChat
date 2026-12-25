using Microsoft.AspNetCore.DataProtection;
using ChatClient.Api.AgentWorkflows;
using ChatClient.Api.AgentWorkflows.GroupChat;
using ChatClient.Api.AgentWorkflows.Runtime;
using ChatClient.Api.Client.Services;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Diagnostics;
using ChatClient.Api.Services;
using ChatClient.Api.Services.AgentRuntime;
using ChatClient.Api.Services.BuiltIn;
using ChatClient.Api.Services.Rag;
using ChatClient.Api.Services.Sandbox;
using ChatClient.Api.Services.Scheduling;
using ChatClient.Api.Services.Seed;
using ChatClient.Api.VoiceInput;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Application.Services.WorkflowState;
using ChatClient.Infrastructure.Repositories;
using ChatClient.Infrastructure.Services.WorkflowState;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MudBlazor.Services;
using Quartz;
using System.Net.Http;

namespace ChatClient.Api;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddApplicationServices(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddCoreServices();
        services.AddPersistenceServices();
        services.AddSchedulingServices();
        services.AddRagServices();
        services.AddAgenticServices();
        services.AddSeeders();
        services.AddUiServices(configuration, environment);
        services.AddHttpClients();

        return services;
    }

    /// <summary>
    /// Registers the existing headless agent runtime without UI, Quartz,
    /// application seeders or hosted knowledge indexing.
    /// </summary>
    public static IServiceCollection AddCliAgentServices(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        // Register the GUI's profile seeders as dependencies without invoking SeedAsync.
        // CompactionProfileService needs CompactionProfileSeeder even for read-only runs.
        services.AddSeeders();
        services.AddCoreServices(includeHostedDataProtection: false);
        services.AddPersistenceServices();
        services.AddRagServices(startBackgroundIndexer: false);
        services.AddAgenticServices();
        services.AddHttpClients();
        return services;
    }

    private static IServiceCollection AddCoreServices(this IServiceCollection services, bool includeHostedDataProtection = true)
    {
        services.AddSingleton<IWorkflowDefinitionCompiler, WorkflowDefinitionCompiler>();
        services.AddSingleton<GroupChatManagerRegistry>();
        services.AddSingleton<IOrchestrationRuntimeWorkflowBuilder, HandoffRuntimeWorkflowBuilder>();
        services.AddSingleton<IOrchestrationRuntimeWorkflowBuilder, GroupChatRuntimeWorkflowBuilder>();
        services.AddSingleton<IOrchestrationRuntimeWorkflowBuilder, SequentialRuntimeWorkflowBuilder>();
        services.AddSingleton<IOrchestrationRuntimeWorkflowBuilder, ConcurrentRuntimeWorkflowBuilder>();
        services.AddScoped<McpServerSessionContext>();
        services.AddSingleton<BuiltInMcpConnectionFactory>();
        services.AddSingleton<ChatManager>();
        services.AddSingleton<ChatClient.Api.Services.Dot.DotTaskDispatcher>();
        services.AddSingleton<IMcpServerConfigService, McpServerConfigService>();
        // A CLI invocation needs the same on-demand key ring and application discriminator,
        // but must not start Data Protection's optional hosted key-ring warmup.
        var dataProtectionStart = services.Count;
        services.AddDataProtection().SetApplicationName("OllamaChat.Mcp");
        if (!includeHostedDataProtection)
            for (var index = services.Count - 1; index >= dataProtectionStart; index--)
                if (services[index].ServiceType == typeof(IHostedService))
                    services.RemoveAt(index);
        services.AddSingleton<McpRemoteTransportFactory>();
        services.AddSingleton<McpRegistryService>();
        services.AddSingleton<ILlmServerConfigService, LlmServerConfigService>();
        services.AddScoped<IMcpClientService, McpClientService>();
        services.AddScoped<IAppToolCatalog, AppToolCatalog>();
        services.AddSingleton<McpSamplingService>();
        services.AddSingleton<IMcpUserInteractionService, McpUserInteractionService>();
        services.AddScoped<UserProfileEditorService>();
        services.AddScoped<WorkflowStateStore>();
        services.AddSingleton(provider => UserProfileStore.OpenDefault(provider.GetRequiredService<IConfiguration>()));
        services.AddSingleton<WorkflowDocumentIntakeService>();
        services.AddSingleton<IOllamaClientService, OllamaService>();
        services.AddSingleton<IOpenAIClientService, OpenAIClientService>();
        services.AddSingleton<IModelCapabilityService, ModelCapabilityService>();
        services.AddSingleton<IServerConnectionTestService, ServerConnectionTestService>();
        services.AddScoped<OllamaServerAvailabilityService>();
        services.AddOptions<VoiceInputOptions>()
            .BindConfiguration(VoiceInputOptions.SectionName);
        services.AddSingleton<IVoiceInputService, VoiceInputService>();

        return services;
    }

    private static IServiceCollection AddPersistenceServices(this IServiceCollection services)
    {
        services.AddSingleton<IAgentTemplateRepository, AgentTemplateRepository>();
        services.AddSingleton<IKnowledgeStoreRepository, KnowledgeStoreRepository>();
        services.AddSingleton<IKnowledgeDocumentStorage, KnowledgeDocumentStorage>();
        services.AddSingleton<ITodoProviderProfileRepository, TodoProviderProfileRepository>();
        services.AddSingleton<IAgentModeProviderProfileRepository, AgentModeProviderProfileRepository>();
        services.AddSingleton<IFileAccessProviderProfileRepository, FileAccessProviderProfileRepository>();
        services.AddSingleton<IAgentSkillsProfileRepository, AgentSkillsProfileRepository>();
        services.AddSingleton<ISandboxProfileRepository, SandboxProfileRepository>();
        services.AddSingleton<ICompactionProfileRepository, CompactionProfileRepository>();
        services.AddSingleton<IRagProviderProfileRepository, RagProviderProfileRepository>();
        services.AddSingleton<IModelRuntimeLimitsRepository, ModelRuntimeLimitsRepository>();
        services.AddSingleton<IWorkflowDefinitionRepository, WorkflowDefinitionRepository>();
        services.AddSingleton<IScheduledTaskRepository, ScheduledTaskRepository>();
        services.AddSingleton<IWorkspaceRepository, WorkspaceRepository>();
        services.AddSingleton<ILlmServerConfigRepository, LlmServerConfigRepository>();
        services.AddSingleton<IMcpServerConfigRepository, McpServerConfigRepository>();
        services.AddSingleton<IUserSettingsRepository, UserSettingsRepository>();
        services.AddSingleton<ISavedChatRepository, FileSavedChatRepository>();
        services.AddSingleton<IWorkflowStateRepository, SqliteWorkflowStateRepository>();
        services.AddSingleton<IWorkflowExecutionPolicy, WorkflowExecutionPolicy>();
        services.AddSingleton<IAgentTemplateService, AgentTemplateService>();
        services.AddSingleton<ITodoProviderProfileService, TodoProviderProfileService>();
        services.AddSingleton<IAgentModeProviderProfileService, AgentModeProviderProfileService>();
        services.AddSingleton<IFileAccessProviderProfileService, FileAccessProviderProfileService>();
        services.AddSingleton<IAgentSkillsProfileService, AgentSkillsProfileService>();
        services.AddSingleton<ILocalMarkdownPluginService, LocalMarkdownPluginService>();
        services.AddSingleton<GitHubPluginInstaller>();
        services.AddSingleton<ISandboxProfileService, SandboxProfileService>();
        services.AddSingleton<ICompactionProfileService, CompactionProfileService>();
        services.AddSingleton<IRagProviderProfileService, RagProviderProfileService>();
        services.AddSingleton<IModelRuntimeLimitsService, ModelRuntimeLimitsService>();
        services.AddSingleton<ICompactionBudgetResolver, CompactionBudgetResolver>();
        services.AddScoped<ICompactionStrategyResolver, CompactionStrategyResolver>();
        services.AddSingleton<IWorkflowDefinitionService, WorkflowDefinitionService>();
        services.AddSingleton<IUserSettingsService, UserSettingsService>();
        services.AddSingleton<ISavedChatService, SavedChatService>();
        services.AddSingleton<ChatClient.Api.Services.Dreaming.DreamingService>();
        services.AddSingleton<IChatTitleGenerator, FirstMessageChatTitleGenerator>();
        services.AddSingleton<IWorkspaceDirectoryService, WorkspaceDirectoryService>();
        services.AddSingleton<IWorkspaceService, WorkspaceService>();
        services.AddSingleton<IWorkspaceResolver, WorkspaceResolver>();
        services.AddSingleton<IKnowledgeStoreService, KnowledgeStoreService>();

        return services;
    }

    private static IServiceCollection AddSchedulingServices(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ScheduledTaskTriggerFactory>();
        services.AddSingleton<ScheduledTaskRuntimeState>();
        services.AddSingleton<ITimerEventPublisher, TimerEventPublisher>();
        services.AddSingleton<IScheduledTaskService, ScheduledTaskService>();
        services.AddOptions<ScheduledTaskManualRunOptions>()
            .BindConfiguration(ScheduledTaskManualRunOptions.SectionName)
            .Validate(static value => value.Timeout > TimeSpan.Zero,
                "Manual run timeout must be greater than zero.")
            .ValidateOnStart();
        services.AddSingleton<ScheduledTaskManualRunService>();
        services.AddSingleton<IScheduledTaskManualRunService>(sp => sp.GetRequiredService<ScheduledTaskManualRunService>());
        services.AddHostedService(sp => sp.GetRequiredService<ScheduledTaskManualRunService>());
        services.AddSingleton<ChatWakeupDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<ChatWakeupDispatcher>());
        services.AddTransient<ScheduledTimerFiredJob>();
        services.AddQuartz();
        services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
        return services;
    }

    private static IServiceCollection AddRagServices(this IServiceCollection services, bool startBackgroundIndexer = true)
    {
        services.AddOptions<KnowledgeIngestionOptions>()
            .BindConfiguration(KnowledgeIngestionOptions.SectionName);
        services.AddSingleton<EmbeddedEmbeddingProviderPool>();
        services.AddSingleton<IKnowledgeEmbeddingProviderResolver, EmbeddingGeneratorResolver>();
        services.AddSingleton<IKnowledgeIndex, LocalKnowledgeIndex>();
        services.AddSingleton<IDocumentMarkdownConverter, MarkItDownMarkdownConverter>();
        services.AddSingleton<IKnowledgeDocumentIngestionService, KnowledgeDocumentIngestionService>();
        services.AddSingleton<IKnowledgeIndexProgressTracker, KnowledgeIndexProgressTracker>();
        services.AddSingleton<KnowledgeIndexBackgroundService>();
        services.AddSingleton<IKnowledgeIndexBackgroundService>(sp => sp.GetRequiredService<KnowledgeIndexBackgroundService>());
        if (startBackgroundIndexer)
            services.AddHostedService(sp => sp.GetRequiredService<KnowledgeIndexBackgroundService>());
        services.AddScoped<IKnowledgeSearchService, KnowledgeSearchService>();
        services.AddScoped<ChatToolbarState>();
        services.AddSingleton<HarnessTelemetryListenerHub>();
        services.AddScoped<HarnessTraceSession>();
        services.AddScoped<ContextCaptureStore>();

        return services;
    }

    private static IServiceCollection AddAgenticServices(this IServiceCollection services)
    {
        services.AddScoped<AgenticRuntimeAgentFactory>();
        services.AddSingleton<ISandboxProvider, DockerSandboxProvider>();
        services.AddSingleton<ISandboxProviderRegistry, SandboxProviderRegistry>();
        services.AddScoped<ISandboxSessionFactory, SandboxSessionFactory>();
        services.AddScoped<HarnessResponseEventProjector>();
        services.AddScoped<IAgenticExecutionRuntime, HttpAgenticExecutionRuntime>();
        services.AddScoped<AgenticChatEngineOrchestrator>();
        services.AddScoped<AgenticChatEngineStreamingBridge>();
        services.AddScoped<OrchestrationWorkflowSessionBootstrapper>();
        services.AddScoped<OrchestrationWorkflowTurnCoordinator>();
        services.AddScoped<OrchestrationWorkflowEventStreamProcessor>();
        services.AddScoped<OrchestrationWorkflowPassExecutor>();
        services.AddScoped<IWorkflowSessionState, WorkflowSessionState>();
        services.AddScoped<IWorkflowSessionParticipantBinder, WorkflowSessionParticipantBinder>();
        services.AddScoped<IWorkflowResultResolver, WorkflowResultResolver>();
        services.AddScoped<IWorkflowExecutionEngine, WorkflowExecutionEngine>();
        services.AddScoped<IAgentDefinitionCatalog, AgentDefinitionCatalog>();
        services.AddOptions<AgentRuntimeOptions>()
            .Validate(static options => options.MaximumWorkflowNestingDepth > 0,
                "MaximumWorkflowNestingDepth must be greater than zero.")
            .ValidateOnStart();
        services.AddScoped<IAgentSessionDefinitionResolver, AgentSessionDefinitionResolver>();
        services.AddScoped<IAgentLaunchCapabilityValidator, AgentLaunchCapabilityValidator>();
        services.AddScoped<WorkflowParticipantResolver>();
        services.AddScoped<IWorkflowParticipantResolver>(sp => sp.GetRequiredService<WorkflowParticipantResolver>());
        services.AddSingleton<IWorkflowDefinitionValidator, WorkflowDefinitionValidator>();
        services.AddScoped<IWorkflowParticipantRuntimeFactory, WorkflowParticipantRuntimeFactory>();
        services.AddScoped<IAgentInputDefinitionProvider, AgentInputDefinitionProvider>();
        services.AddScoped<IAgentDefinitionModelRequirementAnalyzer, WorkflowModelRequirementAnalyzer>();
        services.AddScoped<IAgentDefinitionLaunchCapabilityAnalyzer, AgentDefinitionLaunchCapabilityAnalyzer>();
        services.AddScoped<IAgentDefinitionLaunchBehaviorAnalyzer, WorkflowLaunchBehaviorAnalyzer>();
        services.AddScoped<IAgentDefinitionDependencyGraph, AgentDefinitionDependencyGraph>();
        services.AddScoped<IWorkflowDefinitionPreflightValidator, WorkflowDefinitionPreflightValidator>();
        services.AddScoped<LlmAgentRuntimeFactory>();
        services.AddScoped<ILlmAgentRuntimeFactory>(sp => sp.GetRequiredService<LlmAgentRuntimeFactory>());
        services.AddScoped<IInlineLlmAgentRuntimeFactory>(sp => sp.GetRequiredService<LlmAgentRuntimeFactory>());
        services.AddScoped<IWorkflowAgentRuntimeFactory, WorkflowAgentRuntimeFactory>();
        services.AddScoped<IAgentRuntimeFactory, AgentRuntimeFactory>();
        services.AddScoped<IAgentRuntimeProtocolExecutor, AgentRuntimeProtocolExecutor>();
        services.AddScoped<IAgentRunContextFactory, AgentRunContextFactory>();
        services.AddScoped<IAgentRunNestingValidator>(sp => new AgentRunNestingValidator(
            sp.GetRequiredService<IOptions<AgentRuntimeOptions>>().Value));
        services.AddScoped<IAgentRunner, AgentRunner>();
        services.AddScoped<HeadlessAgentExecutor>();
        services.AddScoped<IAgentExecutionService>(sp => sp.GetRequiredService<HeadlessAgentExecutor>());
        services.AddScoped<IHeadlessAgentExecutor>(sp => sp.GetRequiredService<HeadlessAgentExecutor>());
        services.AddScoped<Func<IAgentRunner>>(sp =>
            () => sp.GetRequiredService<IAgentRunner>());
        services.AddScoped<IWorkflowParticipantInvoker, WorkflowParticipantInvoker>();
        services.AddScoped<IChatEngineOrchestrator>(sp => sp.GetRequiredService<AgenticChatEngineOrchestrator>());
        services.AddScoped<IChatEngineStreamingBridge>(sp => sp.GetRequiredService<AgenticChatEngineStreamingBridge>());
        services.AddScoped<ChatSessionIdentity>();
        services.AddScoped<ChatElicitationMailbox>();
        services.AddScoped<UnifiedAgentRuntimeChatSessionService>();


        services.AddScoped<ILlmChatClientFactory, LlmChatClientFactory>();
        services.AddOptions<AgenticToolInvocationPolicyOptions>()
            .BindConfiguration("ChatEngine:ToolPolicy")
            .Validate(static options => options.TimeoutSeconds >= 0,
                "Tool timeout must be non-negative.")
            .Validate(static options => options.InteractiveTimeoutSeconds >= 0,
                "Interactive tool timeout must be non-negative.")
            .Validate(static options => options.MaxRetries >= 0,
                "Tool retry count must be non-negative.")
            .Validate(static options => options.RetryDelayMs >= 0,
                "Tool retry delay must be non-negative.")
            .ValidateOnStart();

        return services;
    }

    private static IServiceCollection AddSeeders(this IServiceCollection services)
    {
        services.AddSingleton<AgentTemplateSeeder>();
        services.AddSingleton<WorkflowDefinitionSeeder>();
        services.AddSingleton<LlmServerConfigSeeder>();
        services.AddSingleton<McpServerConfigSeeder>();
        services.AddSingleton<SandboxProfileSeeder>();
        services.AddSingleton<CompactionProfileSeeder>();

        return services;
    }

    private static IServiceCollection AddUiServices(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var signalRTimeouts = BlazorSignalRTimeoutOptions.FromConfiguration(configuration);

        services.AddOptions<BlazorSignalRTimeoutOptions>()
            .BindConfiguration(BlazorSignalRTimeoutOptions.SectionName)
            .PostConfigure(static options =>
            {
                var normalized = options.Normalize();
                options.ServerTimeoutSeconds = normalized.ServerTimeoutSeconds;
                options.ClientTimeoutSeconds = normalized.ClientTimeoutSeconds;
                options.HandshakeTimeoutSeconds = normalized.HandshakeTimeoutSeconds;
                options.KeepAliveIntervalSeconds = normalized.KeepAliveIntervalSeconds;
            });

        services.AddRazorPages();
        services.AddServerSideBlazor()
            .AddCircuitOptions(options => options.DetailedErrors = environment.IsDevelopment())
            .AddHubOptions(options =>
            {
                options.ClientTimeoutInterval = signalRTimeouts.ClientTimeout;
                options.HandshakeTimeout = signalRTimeouts.HandshakeTimeout;
                options.KeepAliveInterval = signalRTimeouts.KeepAliveInterval;
            });

        services.AddMudServices();
        services.AddSingleton<IMcpServerInternalEditorRegistry, McpServerInternalEditorRegistry>();

        services.AddHostedService(sp => sp.GetRequiredService<ChatManager>());
        services.AddHostedService(sp => sp.GetRequiredService<ChatClient.Api.Services.Dot.DotTaskDispatcher>());
        services.AddHostedService<ChatClient.Api.Services.Dreaming.DreamingWorker>();
        services.AddSingleton<ChatSelection>();

        return services;
    }

    private static IServiceCollection AddHttpClients(this IServiceCollection services)
    {
        services.AddTransient<HttpLoggingHandler>();
        services.AddHttpClient();
        services.AddHttpClient("ollama")
            .AddHttpMessageHandler<HttpLoggingHandler>();
        services.AddHttpClient("ollama-insecure")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
            })
            .AddHttpMessageHandler<HttpLoggingHandler>();

        return services;
    }
}
