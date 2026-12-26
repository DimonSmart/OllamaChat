using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Client.Services.Agentic;

internal sealed record ResolvedAgentProfiles(
    TodoProviderProfile? Todo,
    AgentModeProviderProfile? Mode,
    FileAccessProviderProfile? FileAccess,
    AgentSkillsProfile? Skills,
    RagProviderProfile? Rag,
    CompactionProfile? Compaction,
    bool IsCliExecution);

public sealed class AgentRuntimeProfileResolver(
    ITodoProviderProfileService todoProviderProfileService,
    IAgentModeProviderProfileService agentModeProviderProfileService,
    IFileAccessProviderProfileService? fileAccessProviderProfileService = null,
    IAgentSkillsProfileService? agentSkillsProfileService = null,
    IRagProviderProfileService? ragProviderProfileService = null,
    ICompactionProfileService? compactionProfileService = null)
{
    internal async Task<ResolvedAgentProfiles> ResolveAsync(AgentRunRequest request)
    {
        var todoProfile = await GetAsync(todoProviderProfileService, request.Agent.TodoProviderProfileId);
        var agentModeProfile = await GetAsync(agentModeProviderProfileService, request.Agent.AgentModeProviderProfileId);
        var executionPolicy = request.RuntimeResources.ExecutionPolicy;
        var isCliExecution = executionPolicy?.Mode == AgentExecutionMode.CliNonInteractive;
        var isPinnedRoot = request.RuntimeResources.IsHeadlessExecution &&
            request.RuntimeResources.RootSavedAgentId == request.Agent.Id;
        var fileAccessProfile = isPinnedRoot
            ? request.RuntimeResources.HeadlessFileAccessProfile
            : await GetAsync(fileAccessProviderProfileService, request.Agent.FileAccessProviderProfileId);
        var skillsProfile = isPinnedRoot
            ? request.RuntimeResources.HeadlessSkillsProfile
            : await GetAsync(agentSkillsProfileService, request.Agent.SkillsProviderProfileId);
        if (request.RuntimeResources.IsHeadlessExecution)
        {
            if (request.Agent.FileAccessProviderProfileId != fileAccessProfile?.Id ||
                request.Agent.SkillsProviderProfileId != skillsProfile?.Id ||
                (!isCliExecution && fileAccessProfile is not null &&
                    (fileAccessProfile.AccessMode != FileAccessMode.ReadOnly ||
                     fileAccessProfile.RequireReadApproval)))
                throw new InvalidOperationException("Headless provider permissions do not match the approved run snapshot.");
        }
        if (isCliExecution)
        {
            if (fileAccessProfile is not null)
            {
                if (!executionPolicy!.AllowRead ||
                    (fileAccessProfile.AccessMode != FileAccessMode.ReadOnly && !executionPolicy.AllowWrite))
                    throw new InvalidOperationException("CLI File Access is not authorized by the root execution policy.");
                // In headless mode the explicit CLI flags are the noninteractive approval.
                fileAccessProfile = new FileAccessProviderProfile
                {
                    Id = fileAccessProfile.Id,
                    Name = fileAccessProfile.Name,
                    Instructions = fileAccessProfile.Instructions,
                    AccessMode = fileAccessProfile.AccessMode,
                    RequireReadApproval = false,
                    RequireWriteApproval = false
                };
            }
            if (request.Agent.EnableShell && (!executionPolicy!.AllowShell || !executionPolicy.AllowWrite))
                throw new InvalidOperationException("CLI sandbox shell requires --allow-shell and --allow-write.");
            if (request.Agent.EnableFileMemory && !executionPolicy!.AllowFileMemory)
                throw new InvalidOperationException("CLI File Memory requires --allow-file-memory.");
        }
        if (request.Agent.SkillsProviderProfileId is Guid skillsProfileId && skillsProfileId != Guid.Empty && skillsProfile is null)
            throw new InvalidOperationException($"Selected Skills Provider profile '{skillsProfileId}' was not found.");
        var ragProfile = await GetAsync(ragProviderProfileService, request.Agent.RagProviderProfileId);
        if (request.Agent.RagProviderProfileId is Guid ragProfileId && ragProfileId != Guid.Empty && ragProfile is null)
            throw new InvalidOperationException($"Selected RAG Provider profile '{ragProfileId}' was not found.");
        if (request.Agent.FileAccessProviderProfileId is Guid fileAccessProfileId && fileAccessProfileId != Guid.Empty && fileAccessProfile is null)
        {
            throw new InvalidOperationException($"Selected File Access Provider profile '{fileAccessProfileId}' was not found.");
        }
        ValidateTodoCompletionConfiguration(request.Agent, todoProfile, agentModeProfile);

        var compactionProfile = await GetAsync(compactionProfileService, request.Agent.CompactionProfileId);
        if (request.Agent.CompactionProfileId is Guid compactionProfileId && compactionProfileId != Guid.Empty && compactionProfile is null)
        {
            throw new InvalidOperationException($"Selected compaction profile '{compactionProfileId}' was not found.");
        }
        return new ResolvedAgentProfiles(todoProfile, agentModeProfile, fileAccessProfile, skillsProfile,
            ragProfile, compactionProfile, isCliExecution);
    }

    private static Task<T?> GetAsync<T>(IProfileService<T>? service, Guid? id) where T : class =>
        id is Guid profileId && profileId != Guid.Empty && service is not null
            ? service.GetByIdAsync(profileId)
            : Task.FromResult<T?>(null);

    internal static void ValidateTodoCompletionConfiguration(
        AgentExecutionSpec agent,
        TodoProviderProfile? todoProfile,
        AgentModeProviderProfile? agentModeProfile)
    {
        ArgumentNullException.ThrowIfNull(agent);

        if (!agent.ContinueUntilTodosComplete)
        {
            return;
        }

        if (todoProfile is null)
        {
            throw new InvalidOperationException(
                "Todo provider is required for autonomous TODO execution.");
        }

        if (agentModeProfile is null)
        {
            throw new InvalidOperationException(
                "Agent mode provider is required for autonomous TODO execution.");
        }

        if (!agentModeProfile.Modes.Any(mode =>
                string.Equals(mode.Name, "execute", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "Selected Agent Mode Provider must contain an \"execute\" mode.");
        }

        if (agent.MaxTodoCompletionIterations is < 1 or > 100)
        {
            throw new InvalidOperationException(
                "Maximum autonomous iterations must be between 1 and 100.");
        }
    }

}
