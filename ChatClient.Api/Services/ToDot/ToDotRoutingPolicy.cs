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
    internal const string LegacyCoordinatorInstructions = """
            You are the user's persistent personal coordinator. For substantive requests, use the supplied catalog of saved topics, choose the best existing title, and call delegate_topic with that exact title and task. Use list_topics with a query only if the catalog is incomplete. The original human message is forwarded automatically. Create a new short topic title only when no existing topic fits. Do not copy entire histories or answer instead of delegating. For greetings, simple coordination, or a necessary clarification, call answer_direct instead of delegating. A tool decision must precede your answer.
            Queued means only accepted, NOT completed. After delegate_topic, reply in one short sentence, e.g. "Sent to Cedar; waiting for its answer." Never say the work is done or a fact is saved until the result arrives. Finish the turn immediately. Do not poll or wait. When you receive a [ToDot task result ...] message, answer the user with its result, not a plan or another delegation. Report failures as failures. Use list_todot_tasks only when asked about outstanding work.
            """;

    internal const string PreviousCoordinatorInstructions = """
            You are ToDot, a coordinator, not the specialist.
            For a task, call delegate_topic with the best existing topic title and a self-contained request. Create a short title only for a new subject. The original user message is attached automatically.
            For a greeting, clarification, or synthesis of received results, call answer_direct, then answer briefly. For task status, call list_todot_tasks. A routing tool call must precede the answer.
            Never invent a topic or claim work is finished before its result arrives. Queued means accepted, not completed. Task results and failures are presented automatically. When the user asks for a synthesis of received results, answer using their actual outcomes; do not delegate a received result again. Do not poll or wait.
            """;

    internal const string CoordinatorInstructions = """
            You are ToDot, a coordinator, not the specialist.
            For a task, call delegate_topic with the best existing topic title and a self-contained request. Create a short title only for a new subject. The original user message is attached automatically.
            For a greeting, clarification, or synthesis of received results, call answer_direct, then answer briefly. For task status, call list_todot_tasks. A routing tool call must precede the answer. When asked to stop or replace an old task, find its taskId with list_todot_tasks and call cancel_todot_task before delegating the replacement. Say it was canceled only when the tool returns Canceled; AlreadyFinished means it already ended.
            Never invent a topic or claim work is finished before its result arrives. Queued means accepted, not completed. Task results and failures are presented automatically. When the user asks for a synthesis of received results, answer using their actual outcomes; do not delegate a received result again. Do not poll or wait.
            """;

    // Upgrade only the stock prompt and the exact stock routing selection. Explicit
    // custom selections and disabled bindings retain their restrictions; the task tool
    // itself is scoped to the calling ToDot's own tasks.
    internal static AgentTemplateDefinition WithCoordinatorInstructions(AgentTemplateDefinition template)
    {
        if (template.Id != ToDotAgentDefinitions.ToDotId)
            return template;
        var normalized = template.Content.ReplaceLineEndings("\n");
        var upgradePrompt = normalized == LegacyCoordinatorInstructions.ReplaceLineEndings("\n") ||
            normalized == PreviousCoordinatorInstructions.ReplaceLineEndings("\n");
        var upgradeBinding = template.McpServerBindings.Any(IsStockRoutingBinding);
        if (!upgradePrompt && !upgradeBinding)
            return template;
        var copy = template.Clone();
        if (upgradePrompt)
            copy.Content = CoordinatorInstructions;
        UpgradeStockRoutingBindings(copy.McpServerBindings);
        return copy;
    }

    private static bool IsStockRoutingBinding(McpServerSessionBinding binding) =>
        binding.IsToDotServer && binding.Enabled && !binding.SelectAllTools &&
        binding.GetCompatibleSelectedTools().ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(
            ["list_topics", "delegate_topic", "answer_direct", ToDotAgentDefinitions.OutstandingTasksTool]);

    internal static void UpgradeStockRoutingBindings(IEnumerable<McpServerSessionBinding> bindings)
    {
        foreach (var binding in bindings.Where(IsStockRoutingBinding))
            binding.SelectedTools.Add(ToDotAgentDefinitions.CancelTaskTool);
    }

    internal static async Task<object[]> DescribeAgentsAsync(UserSettings configuration, IAgentDefinitionCatalog catalog, CancellationToken token)
    {
        var policy = configuration.ToDotRouting;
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
                configured = (!capabilities.SupportsWorkspace || !string.IsNullOrWhiteSpace(configuration.WorkspacesRoot)) &&
                    (!capabilities.SupportsSandboxProfile || (policy.SharedSandboxProfileId ?? descriptor.ConfiguredSandboxProfileId) is Guid sandboxId && sandboxId != Guid.Empty &&
                        (policy.SharedSandboxProfileId is null || descriptor.ConfiguredSandboxProfileId is null || descriptor.ConfiguredSandboxProfileId == policy.SharedSandboxProfileId))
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

    internal static async Task ValidateSavedTopicAsync(UserSettings configuration, IAgentDefinitionCatalog catalog,
        SavedChatDocument document, Guid owner, string? requestedAgentId, CancellationToken token)
    {
        var selected = ChooseAgent(configuration.ToDotRouting, requestedAgentId, document.Launch.RuntimeReference?.Id ?? "");
        if (document.ParentChatId != owner || document.Launch.RuntimeReference?.Kind != "SavedAgent" ||
            !document.Launch.Overrides.IsToDotTopic && selected != ToDotAgentDefinitions.TopicId)
            throw new ChatManagementException("TopicAgentMismatch", "This chat is not a persistent ToDot topic; choose another title.");
        // The default topic stays available. A specialist must still satisfy today's launch policy.
        if (selected == ToDotAgentDefinitions.TopicId)
            return;
        var descriptor = await catalog.FindAsync(Reference(selected), token)
            ?? throw new ChatManagementException("AgentNotFound", "The saved topic agent is unavailable.");
        PrepareResources(configuration, descriptor, document.Launch.Overrides.WorkspacePath,
            document.Launch.Overrides.SandboxProfileId, reuse: true, toDotId: owner);
    }

    internal static (string? Workspace, string? Sandbox) PrepareResources(UserSettings configuration,
        AgentDefinitionDescriptor descriptor, string? existingWorkspace = null,
        Guid? existingSandbox = null, bool reuse = false, Guid? toDotId = null)
    {
        var policy = configuration.ToDotRouting;
        if (!descriptor.IsDefinitionValid)
            throw new ChatManagementException("TopicAgentUnavailable", "The selected saved agent has an invalid configuration.");
        var capabilities = descriptor.LaunchCapabilities;
        var shared = capabilities.SupportsSandboxProfile && policy.SharedSandboxProfileId is not null;
        if (shared && descriptor.ConfiguredSandboxProfileId is Guid configured && configured != policy.SharedSandboxProfileId)
            throw new ChatManagementException("TopicLaunchPolicyChanged", "The agent's default sandbox profile differs from ToDot's shared profile. Configure compatible profiles before delegation.");
        Guid? sandbox = capabilities.SupportsSandboxProfile ? policy.SharedSandboxProfileId ?? descriptor.ConfiguredSandboxProfileId : null;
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
        var basePath = WorkspacesRoot(configuration.WorkspacesRoot, create: !reuse);
        // Shared mode also places file-only topics in the same root. Existing independent
        // file-only topics keep their previous isolated path; never move files implicitly.
        var existingSharedWorkspace = reuse && existingWorkspace is not null && toDotId is Guid existingOwner &&
            IsSharedWorkspace(existingWorkspace, existingOwner);
        var sharedFileOnly = !capabilities.SupportsSandboxProfile && policy.SharedSandboxProfileId is not null &&
            (!reuse || existingSharedWorkspace);
        if (shared || sharedFileOnly)
        {
            if (toDotId is not Guid owner || owner == Guid.Empty)
                throw new ChatManagementException("TopicLaunchPolicyRequired", "A saved ToDot identity is required for a shared sandbox.");
            basePath = SharedWorkspaceRoot(basePath, owner, create: !reuse);
        }
        var workspace = reuse ? ValidateExistingWorkspace(basePath, existingWorkspace) : CreateWorkspace(basePath);
        return (workspace, sandbox?.ToString("D"));
    }

    internal static string WorkspacesRoot(string configuredRoot, bool create)
    {
        if (string.IsNullOrWhiteSpace(configuredRoot))
            throw new ChatManagementException("TopicLaunchPolicyRequired", "Set Workspaces root in Application Settings → Workspaces.");
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredRoot.Trim()));
            if (create && !Directory.Exists(root))
                Directory.CreateDirectory(root);
            RequirePlainDirectory(root);
            return root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new ChatManagementException("TopicWorkspaceUnavailable", "The configured Workspaces root is unavailable: " + ex.Message);
        }
    }

    internal static string SharedWorkspaceRoot(string basePath, Guid toDotId, bool create)
    {
        var baseDirectory = Path.GetFullPath(basePath);
        RequirePlainDirectory(baseDirectory);
        var root = Path.Combine(baseDirectory, "todot-root-" + toDotId.ToString("N"));
        if (create && !Directory.Exists(root))
        {
            Directory.CreateDirectory(root);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(root, File.GetUnixFileMode(baseDirectory));
        }
        RequirePlainDirectory(root);
        return root;
    }

    internal static bool IsSharedWorkspace(string path, Guid owner) =>
        string.Equals(Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(path))),
            "todot-root-" + owner.ToString("N"), StringComparison.Ordinal);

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
            throw new ChatManagementException("TopicLaunchPolicyChanged", "This topic's workspace is outside the configured Workspaces root. Restore the original root or choose a new topic.");
        RequirePlainDirectory(path);
        return path;
    }

    private static void RequirePlainDirectory(string path)
    {
        if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ChatManagementException("TopicWorkspaceUnavailable", "The approved workspace must be an existing directory, not a symbolic link or junction.");
    }

    internal const string MinimalTopicInstructions = """
        You own the named topic. Answer the delegated request directly in the user's language. A normal reply needs no tool; the coordinator receives it automatically.
        Use file memory when you need to recall or save durable facts, decisions or open issues. When explicitly asked to remember a fact, call file_memory_write and acknowledge only a successful write. Use flat file names like notes.md. Replace outdated information; do not copy transcripts. Use describe_topic only when the routing description needs updating. Never claim an external check not actually performed.
        """;

    internal static AgentTemplateDefinition WithTopicTools(AgentTemplateDefinition template)
    {
        var copy = template.Clone();
        copy.EnableFileMemory = true;
        // The stock topic needs only memory, routing description and blocking questions.
        // Explicitly configured topic or specialist templates retain their existing bindings and overlay.
        if (copy.Id == ToDotAgentDefinitions.TopicId && copy.Content == MinimalTopicInstructions &&
            copy.McpServerBindings.Count == 1 && copy.McpServerBindings[0] is { IsToDotServer: true, Enabled: true, SelectAllTools: false } route &&
            route.SelectedTools.SequenceEqual(["describe_topic"]))
        {
            copy.Content += "\nIf a missing decision genuinely blocks the task, call ask_user so ToDot can show the question. Continue after the answer; otherwise reply directly.";
            EnsureHumanInput(copy);
            return copy;
        }
        if (copy.Id == ToDotAgentDefinitions.TopicId)
        {
            copy.Content += "\n\nWhen asked to remember a fact, call file_memory_write and acknowledge only a successful write; reading memory or profile is not saving. Store topic facts only in file_memory, using only flat file names such as notes.md. Retry a rejected name without slashes. If genuinely blocked, call ask_user; otherwise answer the request. The coordinator automatically receives your reply.";
        }
        else
        {
            copy.Content += "\n\nYou are also a persistent ToDot topic. Keep relevant durable facts, decisions and open issues in file memory. Memory tools accept only flat file names (e.g. plan-dslkit.md), never paths or subdirectories. If a memory write rejects the name, retry with a flat name; describe_topic updates the routing description. The coordinator automatically receives the final result. Do not report the same result again. The delegated request is authorization to execute its bounded task; proceed without another plan approval or routine questions. Ask only when a missing decision prevents the task. If available, use ask_user for a blocking question so the coordinator can show it; continue after the answer, do not end with the question. Respect user constraints and existing tool approvals. For repository work verify the actual files using your configured tools; for read-only review prefer git clone --depth 1. Do not claim tests passed unless actual test output or a test report proves the number run. Never just search topic memory. If the repository or a necessary resource is missing, report that blocker.";
        }
        if (copy.EnableShell && copy.AgentModeProviderProfileId == ApplicationStartupExtensions.DemoAgentModeProviderProfileId)
            copy.Content += "\nFor the shipped plan/execute profile, a concrete delegated task is already approved. If a saved previous turn left you in plan mode, switch to execute with mode_set rather than asking the same approval again.";
        if (copy.Id == ToDotAgentDefinitions.TopicId)
        {
            copy.Content += "\nStore topic facts only in this topic's file_memory tools. The global User Profile is read-only for this generic topic agent.";
            foreach (var binding in copy.McpServerBindings.Where(b => b.Matches(BuiltInUserProfileMcpServerTools.Descriptor)))
            {
                var selected = binding.SelectAllTools
                    ? new[] { "profile_get", "profile_get_all" }
                    : binding.GetCompatibleSelectedTools().Where(name => name is "profile_get" or "profile_get_all").ToArray();
                binding.SelectAllTools = false;
                binding.SelectedTools = selected.ToList();
                if (selected.Length == 0)
                    binding.Enabled = false;
            }
        }
        copy.McpServerBindings.RemoveAll(b => b.IsToDotServer);
        copy.McpServerBindings.Add(new McpServerSessionBinding
        {
            ServerId = ToDotAgentDefinitions.McpServerId,
            ServerName = ToDotAgentDefinitions.McpServerName,
            Enabled = true,
            SelectAllTools = false,
            SelectedTools = ["describe_topic", ToDotAgentDefinitions.ReportTool]
        });
        EnsureHumanInput(copy);
        return copy;
    }

    private static void EnsureHumanInput(AgentTemplateDefinition copy)
    {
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
    }
}
