using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Domain.Models;
using Microsoft.Agents.AI;
using System.Diagnostics;
using System.Text.Json;

#pragma warning disable MAAI001

namespace ChatClient.Api.Client.Services.Agentic;

// Prepare a replacement conversation without touching the active session.
// Ownership transfers only when the caller commits the fully restored state.
internal sealed class SavedChatRestorer(
    IAgentSessionDefinitionResolver? definitionResolver,
    IAgentDefinitionCatalog definitionCatalog,
    IAgentTemplateService agentTemplateService,
    ChatSessionRuntimeBuilder runtimeBuilder,
    ILogger logger)
{
    internal async Task<PreparedSavedChatRestore> PrepareAsync(
        SavedChatDocument chat,
        AgentDefinitionKind kind,
        CancellationToken cancellationToken,
        IProgress<ChatSessionRestoreProgress>? progress,
        long restoreStartedAt)
    {

        var runtimeReference = chat.Launch.RuntimeReference
            ?? throw new InvalidOperationException("Saved chat runtime reference is missing.");
        var reference = new AgentDefinitionReference(kind, runtimeReference.Id);
        var resolutionRequest = new AgentSessionDefinitionRequest
        {
            UiModelSelection = chat.Launch.Model is null ? new ServerModelSelection(null, null) : new ServerModelSelection(chat.Launch.Model.ServerId, chat.Launch.Model.ModelName),
            Inputs = new Dictionary<string, string>(chat.Launch.Inputs, StringComparer.OrdinalIgnoreCase),
            Overrides = new AgentSessionOverrides
            {
                WorkspacePath = chat.Launch.Overrides.WorkspacePath,
                SandboxProfileId = chat.Launch.Overrides.SandboxProfileId,
                IsToDotTopic = chat.Launch.Overrides.IsToDotTopic,
                ToDotExecution = chat.Launch.Overrides.ToDotExecution?.Snapshot(),
                McpServerBindings = chat.Launch.Overrides.McpServerBindings?.Select(static binding => binding.Clone()).ToList()
            }
        };
        var resolver = definitionResolver ?? throw new InvalidOperationException("Saved chat restore is unavailable because the definition resolver is not configured.");
        progress?.Report(new ChatSessionRestoreProgress(
            ChatSessionRestoreStage.ResolvingDefinition,
            "Resolving agent configuration..."));
        // ResolveAsync already validates the same definition and launch request.
        // Do not validate twice (including remote model discovery).
        var resolved = await resolver.ResolveAsync(reference, resolutionRequest, cancellationToken);
        if (!resolved.Validation.CanLaunch)
            throw new InvalidOperationException(string.Join(" ", resolved.Validation.Problems.Select(static problem => problem.Message)));
        logger.LogInformation("Saved chat definition resolved. ChatId={ChatId}, ElapsedMs={ElapsedMs}", chat.Id, Stopwatch.GetElapsedTime(restoreStartedAt).TotalMilliseconds);
        HarnessSessionSnapshot? nativeSnapshot = null;
        if (kind == AgentDefinitionKind.SavedAgent)
        {
            try
            {
                var savedNativeSession = chat.NativeSession
                    ?? throw new InvalidOperationException("The saved chat does not contain a resumable Harness session.");
                nativeSnapshot = JsonSerializer.Deserialize<HarnessSessionSnapshot>(savedNativeSession.SnapshotJson)
                    ?? throw new JsonException("The snapshot is empty.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The saved chat contains an invalid Harness session snapshot.");
            }

            if (nativeSnapshot.FormatVersion != HarnessSessionSnapshot.CurrentFormatVersion)
                throw new InvalidOperationException($"Harness session snapshot format {nativeSnapshot.FormatVersion} is not supported.");
            ValidateSnapshotStructure(nativeSnapshot);
            if (!Guid.TryParse(reference.Id, out var savedAgentId) || nativeSnapshot.SavedAgentId != savedAgentId ||
                resolved.DefaultModel is null || nativeSnapshot.ModelServerId != resolved.DefaultModel.ServerId ||
                !string.Equals(nativeSnapshot.ModelName, resolved.DefaultModel.ModelName, StringComparison.Ordinal) ||
                !ChatSessionRuntimeBuilder.HaveEquivalentWorkspacePaths(resolutionRequest.Overrides.WorkspacePath, nativeSnapshot.Overrides.WorkspacePath) ||
                resolutionRequest.Overrides.SandboxProfileId != nativeSnapshot.Overrides.SandboxProfileId ||
                resolutionRequest.Overrides.IsToDotTopic != nativeSnapshot.Overrides.IsToDotTopic ||
                !ToDotExecutionSettings.Equivalent(resolutionRequest.Overrides.ToDotExecution, nativeSnapshot.Overrides.ToDotExecution) ||
                resolutionRequest.Overrides.IsToDotTopic && chat.ParentChatId is null ||
                !HaveEquivalentMcpBindings(resolutionRequest.Overrides.McpServerBindings, nativeSnapshot.Overrides.McpServerBindings))
                throw new InvalidOperationException("The saved Harness session is incompatible with its saved launch configuration.");
            var template = await agentTemplateService.GetByIdAsync(savedAgentId)
                ?? throw new InvalidOperationException("The Saved Agent used by this chat was deleted.");
            if (template.UpdatedAt != nativeSnapshot.AgentUpdatedAt)
                throw new InvalidOperationException("The saved Harness session was created with an older agent configuration.");
        }
        var request = new ChatEngineSessionStartRequest
        {
            Configuration = new AppChatConfiguration(chat.Launch.Model?.ModelName ?? string.Empty, []),
            Agents = [],
            RuntimeReference = resolved.RuntimeReference,
            RuntimeDefaultModel = resolved.DefaultModel,
            LaunchBehavior = Enum.TryParse<AgentLaunchBehavior>(chat.Launch.LaunchBehavior, out var launchBehavior)
                ? launchBehavior
                : resolved.Descriptor.LaunchBehavior,
            RuntimeInputs = new Dictionary<string, string>(resolved.Inputs, StringComparer.OrdinalIgnoreCase),
            Overrides = resolutionRequest.Overrides,
            RuntimeParticipant = resolved.PresentationParticipant
        };
        var descriptor = await definitionCatalog.GetRequiredAsync(request.RuntimeReference!, cancellationToken);
        SandboxSessionHandle? sandbox = null;
        HarnessAgentRuntimeDefinition? runtime = null;
        ISessionToolApprovalCoordinator? coordinator = null;
        try
        {
            sandbox = await runtimeBuilder.CreateSandboxSessionAsync(request, descriptor, chat.Id.ToString("N"), cancellationToken, CreateRestoreSandboxProgress(progress), chat.ParentChatId);
            if (sandbox is not null)
                logger.LogInformation("Saved chat sandbox prepared. ChatId={ChatId}, ElapsedMs={ElapsedMs}", chat.Id, Stopwatch.GetElapsedTime(restoreStartedAt).TotalMilliseconds);
            if (kind == AgentDefinitionKind.SavedAgent)
            {
                progress?.Report(new ChatSessionRestoreProgress(
                    ChatSessionRestoreStage.RestoringAgentSession,
                    "Restoring agent session..."));
                var policy = new SessionToolApprovalPolicy();
                policy.SetWorkspace(sandbox?.WorkspacePath ?? request.Overrides.WorkspacePath);
                coordinator = new SessionToolApprovalCoordinator();
                runtime = await runtimeBuilder.CreateDirectRuntimeAsync(request, chat.Id, coordinator, policy, sandbox, cancellationToken, chat.ParentChatId);
                var session = await runtime.Agent.DeserializeSessionAsync(nativeSnapshot!.Session, cancellationToken: cancellationToken);
                logger.LogInformation("Saved chat agent session restored. ChatId={ChatId}, ElapsedMs={ElapsedMs}", chat.Id, Stopwatch.GetElapsedTime(restoreStartedAt).TotalMilliseconds);
                if (await agentTemplateService.GetByIdAsync(nativeSnapshot.SavedAgentId) is null)
                    throw new InvalidOperationException("The Saved Agent used by this chat was deleted.");
                return new PreparedSavedChatRestore(request, chat, sandbox, runtime, session, coordinator, policy, runtime.SourceSpec.AgentId);
            }

            return new PreparedSavedChatRestore(request, chat, sandbox, null, null, null, null, string.Empty);
        }
        catch (Exception ex)
        {
            runtime?.Dispose();
            if (sandbox is not null)
                await runtimeBuilder.DisposeSandboxAfterRestoreFailureAsync(sandbox);
            logger.LogWarning(ex, "Saved chat restore preparation failed.");
            throw new InvalidOperationException("Could not restore the saved chat. The current conversation is unchanged.");
        }
    }

    private static IProgress<ChatSessionStartProgress>? CreateRestoreSandboxProgress(
        IProgress<ChatSessionRestoreProgress>? progress)
    {
        if (progress is null)
            return null;

        return new CallbackProgress<ChatSessionStartProgress>(value =>
        {
            var stage = value.Stage switch
            {
                ChatSessionStartStage.CheckingSandboxAvailability => ChatSessionRestoreStage.CheckingSandboxAvailability,
                ChatSessionStartStage.StartingSandbox => ChatSessionRestoreStage.StartingSandbox,
                ChatSessionStartStage.VerifyingSandbox => ChatSessionRestoreStage.VerifyingSandbox,
                _ => (ChatSessionRestoreStage?)null
            };
            if (stage is not null)
                progress.Report(new ChatSessionRestoreProgress(stage.Value, value.Message));
        });
    }

    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static void ValidateSnapshotStructure(HarnessSessionSnapshot snapshot)
    {
        if (snapshot.Overrides is null ||
            snapshot.Session.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
            !AreValidMcpBindings(snapshot.Overrides.McpServerBindings))
        {
            throw new InvalidOperationException("The selected file is not a valid Harness session snapshot.");
        }
    }

    private static bool AreValidMcpBindings(IReadOnlyCollection<McpServerSessionBinding>? bindings) =>
        bindings is null || bindings.All(static binding =>
            binding is not null &&
            binding.SelectedTools is not null &&
            binding.Roots is not null &&
            binding.Parameters is not null &&
            binding.SelectedTools.All(static tool => tool is not null) &&
            binding.Roots.All(static root => root is not null));

    private static bool HaveEquivalentMcpBindings(
        IReadOnlyCollection<McpServerSessionBinding>? left,
        IReadOnlyCollection<McpServerSessionBinding>? right)
    {
        var unmatched = (right ?? []).ToList();
        foreach (var binding in left ?? [])
        {
            var normalized = binding.IsToDotServer ? binding.Clone() : binding;
            var index = unmatched.FindIndex(candidate => HaveEquivalentMcpBinding(normalized,
                candidate.IsToDotServer ? candidate.Clone() : candidate));
            if (index < 0)
                return false;
            unmatched.RemoveAt(index);
        }

        return unmatched.Count == 0;
    }

    private static bool HaveEquivalentMcpBinding(McpServerSessionBinding left, McpServerSessionBinding right) =>
        left.BindingId == right.BindingId &&
        left.ServerId == right.ServerId &&
        string.Equals(left.ServerName?.Trim(), right.ServerName?.Trim(), StringComparison.OrdinalIgnoreCase) &&
        left.Enabled == right.Enabled &&
        left.SelectAllTools == right.SelectAllTools &&
        HaveEquivalentValues(left.SelectedTools, right.SelectedTools) &&
        HaveEquivalentValues(left.Roots, right.Roots) &&
        HaveEquivalentParameters(left.Parameters, right.Parameters);

    private static bool HaveEquivalentValues(IEnumerable<string> left, IEnumerable<string> right) =>
        left.Order(StringComparer.Ordinal).SequenceEqual(right.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    private static bool HaveEquivalentParameters(
        IReadOnlyDictionary<string, string?> left,
        IReadOnlyDictionary<string, string?> right)
    {
        if (left.Count != right.Count)
            return false;

        var unmatched = right.ToList();
        foreach (var (key, value) in left)
        {
            var index = unmatched.FindIndex(pair =>
                string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(pair.Value, value, StringComparison.Ordinal));
            if (index < 0)
                return false;
            unmatched.RemoveAt(index);
        }

        return unmatched.Count == 0;
    }
}

internal sealed class PreparedSavedChatRestore(
    ChatEngineSessionStartRequest request,
    SavedChatDocument chat,
    SandboxSessionHandle? sandbox,
    HarnessAgentRuntimeDefinition? runtime,
    AgentSession? session,
    ISessionToolApprovalCoordinator? coordinator,
    SessionToolApprovalPolicy? policy,
    string runtimeAgentId) : IAsyncDisposable
{
    public ChatEngineSessionStartRequest Request { get; } = request;
    public SavedChatDocument Chat { get; } = chat;
    public SandboxSessionHandle? Sandbox { get; private set; } = sandbox;
    public HarnessAgentRuntimeDefinition? Runtime { get; private set; } = runtime;
    public AgentSession? Session { get; } = session;
    public ISessionToolApprovalCoordinator? Coordinator { get; } = coordinator;
    public SessionToolApprovalPolicy? Policy { get; } = policy;
    public string RuntimeAgentId { get; } = runtimeAgentId;

    public void TransferOwnership()
    {
        Runtime = null;
        Sandbox = null;
    }

    public async ValueTask DisposeAsync()
    {
        Runtime?.Dispose();
        if (Sandbox is not null)
            await Sandbox.DisposeAsync();
    }
}
