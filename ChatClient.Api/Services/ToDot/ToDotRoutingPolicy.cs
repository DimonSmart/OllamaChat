using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services.BuiltIn;
using ChatClient.Api.Startup;
using ChatClient.Application.Services;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services.ToDot;

/// <summary>Project the user's explicit launch policy; never accept model-supplied host paths or sandbox profiles.</summary>
internal static class ToDotRoutingPolicy
{
    internal static async Task<object[]> DescribeAgentsAsync(ToDotRoutingSettings policy, IAgentDefinitionCatalog catalog, CancellationToken token)
    {
        var agents = new List<object>();
        foreach (var id in policy.AgentTemplateIds.Distinct().Where(policy.Allows).Where(id => id != ToDotAgentDefinitions.TopicId).Take(32))
        {
            var descriptor = await catalog.FindAsync(Reference(id), token);
            if (descriptor is null || descriptor.DefinitionProblems.Count != 0)
                continue;
            var capabilities = descriptor.LaunchCapabilities;
            agents.Add(new
            {
                agentId = id,
                name = descriptor.Name,
                description = descriptor.Description,
                workspaceRequired = capabilities.SupportsWorkspace,
                sandboxRequired = capabilities.SupportsSandboxProfile,
                mcpServers = descriptor.DefaultMcpServerBindings.Where(b => b.Enabled).Take(8).Select(b => new
                { name = b.ServerName, tools = b.SelectAllTools ? ["all"] : b.SelectedTools.Take(16).ToArray() }),
                configured = (!capabilities.SupportsWorkspace || policy.WorkspaceId is not null) &&
                    (!capabilities.SupportsSandboxProfile || descriptor.ConfiguredSandboxProfileId is Guid sandboxId && sandboxId != Guid.Empty)
            });
        }
        return agents.ToArray();
    }

    internal static AgentDefinitionReference Reference(Guid agentId) => new(AgentDefinitionKind.SavedAgent, agentId.ToString("D"));

    internal static Guid ChooseAgent(ToDotRoutingSettings policy, string? requestedAgentId, string? existingAgentId = null)
    {
        Guid? requested = null;
        if (!string.IsNullOrWhiteSpace(requestedAgentId))
        {
            if (!Guid.TryParse(requestedAgentId, out var parsed) || !policy.Allows(parsed))
                throw new ChatManagementException("TopicAgentNotAllowed", "Choose an agent from the allowed ToDot templates in Application Settings.");
            requested = parsed;
        }
        if (existingAgentId is not null)
        {
            if (!Guid.TryParse(existingAgentId, out var existing) || !policy.Allows(existing))
                throw new ChatManagementException("TopicAgentNotAllowed", "This topic's agent is no longer allowed. Check ToDot settings.");
            if (requested is not null && requested != existing)
                throw new ChatManagementException("TopicAgentMismatch", "This topic has a different saved agent. Choose another topic title for a different agent; the old topic is unchanged.");
            return existing;
        }
        return requested ?? ToDotAgentDefinitions.TopicId;
    }

    internal static async Task<(string? Workspace, string? Sandbox)> PrepareResourcesAsync(ToDotRoutingSettings policy,
        AgentDefinitionDescriptor descriptor, IWorkspaceResolver workspaceResolver, CancellationToken token, string? existingWorkspace = null,
        Guid? existingSandbox = null, bool reuse = false)
    {
        if (!descriptor.IsDefinitionValid)
            throw new ChatManagementException("TopicAgentUnavailable", "The selected saved agent has an invalid configuration.");
        var capabilities = descriptor.LaunchCapabilities;
        Guid? sandbox = capabilities.SupportsSandboxProfile ? descriptor.ConfiguredSandboxProfileId : null;
        if (capabilities.SupportsSandboxProfile && (sandbox is null || sandbox == Guid.Empty))
            throw new ChatManagementException("TopicLaunchPolicyRequired", "Set Default sandbox profile on this saved agent in Agents → Edit template → Tools before delegating.");
        if (reuse && existingSandbox != sandbox)
            throw new ChatManagementException("TopicLaunchPolicyChanged", "This topic has a different sandbox profile. Restore the agent template's default or choose a new topic.");
        if (!capabilities.SupportsWorkspace)
        {
            if (reuse && existingWorkspace is not null)
                throw new ChatManagementException("TopicLaunchPolicyChanged", "This topic has a different workspace requirement. Choose a new topic.");
            return (null, sandbox?.ToString("D"));
        }
        if (policy.WorkspaceId is not Guid workspaceId || workspaceId == Guid.Empty)
            throw new ChatManagementException("TopicLaunchPolicyRequired", "Select a saved base workspace in Application Settings → ToDot before delegating to this agent.");
        ResolvedWorkspace baseWorkspace;
        try
        {
            baseWorkspace = await workspaceResolver.ResolveAsync(new WorkspaceSelection(WorkspaceId: workspaceId), token)
                ?? throw new ChatManagementException("TopicLaunchPolicyRequired", "The selected base workspace is unavailable.");
        }
        catch (WorkspaceException ex)
        {
            throw new ChatManagementException("TopicWorkspaceUnavailable", ex.Message);
        }
        var basePath = Path.GetFullPath(baseWorkspace.Path);
        var workspace = reuse ? ValidateExistingWorkspace(basePath, existingWorkspace) : CreateWorkspace(basePath);
        return (workspace, sandbox?.ToString("D"));
    }

    internal static string CreateWorkspace(string basePath)
    {
        var root = Path.GetFullPath(basePath);
        RequirePlainDirectory(root);
        var child = Path.Combine(root, "todot-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(child) || File.Exists(child))
            throw new IOException("Topic workspace already exists.");
        Directory.CreateDirectory(child);
        // A Docker UID can write only when the user-approved base permits it. Preserve its
        // Unix mode (the process umask otherwise removes explicit group/other write permissions).
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(child, File.GetUnixFileMode(root));
        return ValidateExistingWorkspace(root, child);
    }

    internal static string ValidateExistingWorkspace(string basePath, string? workspace)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(basePath));
        RequirePlainDirectory(root);
        if (string.IsNullOrWhiteSpace(workspace) || !Path.IsPathFullyQualified(workspace))
            throw new ChatManagementException("TopicLaunchPolicyChanged", "This topic has no approved workspace. Choose a new topic.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        var name = Path.GetFileName(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetDirectoryName(path), root, comparison) || !name.StartsWith("todot-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[6..], "N", out _))
            throw new ChatManagementException("TopicLaunchPolicyChanged", "This topic's workspace is outside the approved base. Choose a new topic.");
        RequirePlainDirectory(path);
        return path;
    }

    private static void RequirePlainDirectory(string path)
    {
        if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ChatManagementException("TopicWorkspaceUnavailable", "The approved workspace must be an existing directory, not a symbolic link or junction.");
    }

    internal static AgentTemplateDefinition WithTopicTools(AgentTemplateDefinition template)
    {
        var copy = template.Clone();
        copy.EnableFileMemory = true;
        copy.Content += "\n\nYou are also a persistent ToDot topic. Keep relevant durable facts, decisions and open issues in file memory. Memory tools accept only flat file names (e.g. plan-dslkit.md), never paths or subdirectories. If a memory write rejects the name, retry with a flat name; describe_topic updates the routing description. The coordinator automatically receives the final result. Do not report the same result again. The delegated request is authorization to execute its bounded task; proceed without another plan approval or routine questions. Ask only when a missing decision prevents the task. If available, use ask_user for a blocking question so the coordinator can show it; continue after the answer, do not end with the question. Respect user constraints and existing tool approvals. For repository work verify the actual files using your configured tools; for read-only review prefer git clone --depth 1. Do not claim tests passed unless actual test output or a test report proves the number run. Never just search topic memory. If the repository or a necessary resource is missing, report that blocker.";
        if (copy.EnableShell && copy.AgentModeProviderProfileId == ApplicationStartupExtensions.DemoAgentModeProviderProfileId)
            copy.Content += "\nFor the shipped plan/execute profile, a concrete delegated task is already approved. If a saved previous turn left you in plan mode, switch to execute with mode_set rather than asking the same approval again.";
        copy.McpServerBindings.RemoveAll(b => b.IsToDotServer);
        copy.McpServerBindings.Add(new McpServerSessionBinding
        {
            ServerId = ToDotAgentDefinitions.McpServerId,
            ServerName = ToDotAgentDefinitions.McpServerName,
            Enabled = true,
            SelectAllTools = false,
            SelectedTools = ["describe_topic", ToDotAgentDefinitions.ReportTool]
        });
        var humanInput = BuiltInUserInteractionMcpServerTools.Descriptor;
        if (!copy.McpServerBindings.Any(binding => binding.Matches(humanInput)))
        {
            copy.McpServerBindings.Add(new McpServerSessionBinding
            {
                ServerId = humanInput.Id,
                ServerName = humanInput.Name,
                Enabled = true,
                SelectAllTools = false,
                SelectedTools = [HumanInputTool.Name]
            });
        }
        return copy;
    }
}
