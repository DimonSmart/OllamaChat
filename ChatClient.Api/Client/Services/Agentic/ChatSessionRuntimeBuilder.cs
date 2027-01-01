using ChatClient.Api.Services.ToDot;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Client.Services.Agentic;

internal sealed class ChatSessionRuntimeBuilder(
    IAgentTemplateService agentTemplateService,
    ISandboxSessionFactory sandboxSessionFactory,
    AgenticRuntimeAgentFactory runtimeAgentFactory,
    ILogger logger)
{
    internal async Task<HarnessAgentRuntimeDefinition> CreateDirectRuntimeAsync(
        ChatEngineSessionStartRequest request,
        Guid persistentChatId,
        ISessionToolApprovalCoordinator approvalCoordinator,
        SessionToolApprovalPolicy approvalPolicy,
        SandboxSessionHandle? sandboxSession,
        CancellationToken cancellationToken, Guid? parentChatId = null)
    {
        if (!Guid.TryParse(request.RuntimeReference!.Id, out var templateId) || request.RuntimeDefaultModel is null)
            throw new InvalidOperationException("The saved agent and model must be resolved before starting a conversation.");

        var template = await agentTemplateService.GetByIdAsync(templateId)
            ?? throw new InvalidOperationException($"Saved agent '{request.RuntimeReference.Id}' was not found.");
        if (request.Overrides.McpServerBindings is not null)
        {
            template = template.Clone();
            template.McpServerBindings = request.Overrides.McpServerBindings
                .Select(static binding => binding.Clone())
                .ToList();
        }

        if (request.Overrides.IsToDotTopic || (template.Id == ToDotAgentDefinitions.TopicId && template.EnableFileMemory))
            template = ToDotRoutingPolicy.WithTopicTools(template);
        else if (template.Id == ToDotAgentDefinitions.ToDotId)
            template = ToDotRoutingPolicy.WithCoordinatorInstructions(template);
        var resolved = ResolvedChatAgentFactory.Resolve(template, request.RuntimeDefaultModel);
        var build = await runtimeAgentFactory.CreateAsync(new AgentRunRequest
        {
            Agent = resolved.Agent,
            ResolvedModel = resolved.Model,
            Configuration = request.Configuration,
            Conversation = [],
            UserMessage = string.Empty,
            RuntimeResources = BuildRuntimeResources(persistentChatId, request.Overrides.WorkspacePath, approvalCoordinator, approvalPolicy, sandboxSession, request.Overrides.IsToDotTopic, parentChatId, request.Overrides.ToDotExecution)
        }, cancellationToken: cancellationToken);
        return build;
    }

    internal static AgentSessionRuntimeResources BuildRuntimeResources(
        Guid persistentChatId,
        string? workspacePath,
        ISessionToolApprovalCoordinator approvalCoordinator,
        SessionToolApprovalPolicy approvalPolicy,
        SandboxSessionHandle? sandboxSession, bool isToDotTopic = false, Guid? parentChatId = null,
        ToDotExecutionSettings? toDotExecution = null) => new()
        {
            PersistentChatId = persistentChatId,
            IsToDotTopic = isToDotTopic,
            ToDotOwnerId = isToDotTopic ? parentChatId : null,
            ToDotExecution = toDotExecution?.Snapshot(),
            WorkspacePath = sandboxSession?.WorkspacePath ?? workspacePath,
            Sandbox = sandboxSession?.Instance,
            AutoApproveSandboxShellCommands = sandboxSession?.AutoApproveShellCommands == true,
            ToolApprovalCoordinator = approvalCoordinator,
            ToolApprovalPolicy = approvalPolicy
        };

    internal async Task<SandboxSessionHandle?> CreateSandboxSessionAsync(
        ChatEngineSessionStartRequest request,
        AgentDefinitionDescriptor descriptor,
        string sessionId,
        CancellationToken cancellationToken,
        IProgress<ChatSessionStartProgress>? progress, Guid? parentChatId = null)
    {
        if (!descriptor.LaunchCapabilities.SupportsSandboxProfile)
        {
            return null;
        }

        if (request.Overrides.SandboxProfileId is not Guid sandboxProfileId || sandboxProfileId == Guid.Empty)
        {
            throw new InvalidOperationException("A sandbox profile is required to start this session.");
        }

        if (string.IsNullOrWhiteSpace(request.Overrides.WorkspacePath))
        {
            throw new InvalidOperationException("A workspace directory is required to start this session.");
        }

        if (request.Overrides.IsToDotTopic && parentChatId is Guid owner)
        {
            if (request.Overrides.ToDotExecution is { } execution)
            {
                if (!ToDotRoutingPolicy.IsSharedWorkspace(request.Overrides.WorkspacePath, owner))
                    throw new InvalidOperationException("The topic must use its ToDot workspace; the existing files were retained.");
                return await sandboxSessionFactory.StartSharedAsync(sandboxProfileId, request.Overrides.WorkspacePath,
                    sessionId, owner, execution, cancellationToken, progress);
            }
            // Existing isolated topics can still be opened for inspection; delegation policy
            // no longer creates isolated topic workspaces or moves their existing files.
            if (ToDotRoutingPolicy.IsSharedWorkspace(request.Overrides.WorkspacePath, owner))
                return await sandboxSessionFactory.StartSharedAsync(sandboxProfileId, request.Overrides.WorkspacePath,
                    sessionId, owner, cancellationToken, progress);
        }

        return await sandboxSessionFactory.StartAsync(
            sandboxProfileId,
            request.Overrides.WorkspacePath,
            sessionId,
            cancellationToken,
            progress);
    }

    internal static bool HaveSameWorkspace(string fileAccessWorkspace, string sandboxWorkspace)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return string.Equals(NormalizeWorkspacePath(fileAccessWorkspace), NormalizeWorkspacePath(sandboxWorkspace), comparison);
    }

    internal static bool HaveEquivalentWorkspacePaths(string? left, string? right)
    {
        if (left is null || right is null)
            return left is null && right is null;

        return HaveSameWorkspace(left, right);
    }

    private static string NormalizeWorkspacePath(string workspacePath)
    {
        try
        {
            // Normalize separators, resolve to absolute path and trim trailing separator
            var sep = Path.DirectorySeparatorChar;
            var alt = Path.AltDirectorySeparatorChar;
            var normalizedInput = workspacePath.Replace('\\', sep).Replace(alt, sep);

            var full = Path.GetFullPath(normalizedInput);
            return Path.TrimEndingDirectorySeparator(full);
        }
        catch (Exception) when (!string.IsNullOrWhiteSpace(workspacePath))
        {
            var sep = Path.DirectorySeparatorChar;
            var alt = Path.AltDirectorySeparatorChar;
            return workspacePath.TrimEnd(sep, alt);
        }
    }

    internal async Task DisposeSandboxAfterRestoreFailureAsync(SandboxSessionHandle sandbox)
    {
        try
        { await sandbox.DisposeAsync(); }
        catch (Exception ex) { logger.LogWarning(ex, "Could not dispose the replacement sandbox after restore preparation failed."); }
    }

}
