using ChatClient.Api.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;
using Microsoft.Agents.AI;

namespace ChatClient.Api.Client.Services.Agentic;

public sealed partial class UnifiedAgentRuntimeChatSessionService
{
    private readonly List<McpServerSessionBinding> _pendingMcpConnections = [];

    internal bool QueueMcpConnection(McpServerConfig config, IReadOnlyList<string> tools)
    {
        lock (_lifecycleLock)
        {
            if (_directRuntimeDefinition is null || _parameters is null || !IsAnswering ||
                _activeSteeringRunId is null || _resetting || RequiresReset)
                throw new InvalidOperationException("The calling chat is no longer available.");
            var existing = McpServerSessionBindingMerger.Merge(
                _directRuntimeDefinition.SourceSpec.McpServerBindings, _parameters.Configuration.McpServerBindings)
                .FirstOrDefault(b => b.ServerId == config.Id);
            if (existing is { Enabled: true } || _pendingMcpConnections.Any(b => b.ServerId == config.Id))
                return false;
            var binding = existing?.Clone() ?? new McpServerSessionBinding
            {
                ServerId = config.Id,
                ServerName = config.Name,
                SelectAllTools = false,
                SelectedTools = tools.ToList()
            };
            binding.Enabled = true;
            if (!binding.SelectAllTools && binding.SelectedTools.Count == 0)
                binding.SelectedTools = tools.ToList();
            _pendingMcpConnections.Add(binding);
            return true;
        }
    }

    // Called after the streaming enumerator ends, before the saved-chat checkpoint.
    // Rebuild using the frozen agent spec, preserving the native session and not
    // changing the saved agent/template or the current turn's runtime tools.
    private async Task ApplyPendingMcpConnectionsAsync(long generation)
    {
        McpServerSessionBinding[] pending;
        lock (_lifecycleLock)
        {
            pending = _pendingMcpConnections.ToArray();
            _pendingMcpConnections.Clear();
        }
        if (pending.Length == 0) return;
        HarnessAgentRuntimeDefinition? next = null;
        string message;
        try
        {
            var old = _directRuntimeDefinition ?? throw new InvalidOperationException();
            var session = _directSession ?? throw new InvalidOperationException();
            var request = _parameters ?? throw new InvalidOperationException();
            var token = _cancellationTokenSource?.Token ?? CancellationToken.None;
            token.ThrowIfCancellationRequested();
            if (_resetting || RequiresReset || generation != Interlocked.Read(ref _generation))
                throw new InvalidOperationException();
            EnsureNoIncompleteBackgroundTasks(old.Agent, session, "reconfigured");
            if (old.Agent.GetService<MessageInjectingChatClient>() is { } injector &&
                (await injector.GetPendingMessagesAsync(session, token)).Count != 0)
                throw new InvalidOperationException("The session still has undelivered input.");
            var state = await old.Agent.SerializeSessionAsync(session, cancellationToken: token);
            var spec = old.SourceSpec.Clone();
            var bindings = McpServerSessionBindingMerger.Merge(spec.McpServerBindings, request.Configuration.McpServerBindings).Select(b => b.Clone()).ToList();
            var configuration = request.Configuration with { McpServerBindings = [] };
            foreach (var added in pending)
            {
                bindings.RemoveAll(b => b.GetBindingKey() == added.GetBindingKey());
                bindings.Add(added.Clone());
            }
            spec.McpServerBindings = bindings;
            next = await runtimeAgentFactory.CreateAsync(new AgentRunRequest
            {
                Agent = spec,
                ResolvedModel = request.RuntimeDefaultModel!,
                Configuration = configuration,
                Conversation = [],
                UserMessage = string.Empty,
                RuntimeResources = BuildRuntimeResources()
            }, cancellationToken: token);
            foreach (var added in pending)
            {
                var loaded = next.ToolSet.MetadataByName.Values.Where(t =>
                    t.ServerName == added.ServerName ||
                    t.ServerName.StartsWith(added.ServerName + " / ", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (loaded.Length == 0 || !added.SelectAllTools &&
                    added.SelectedTools.Any(name => !loaded.Any(t => t.ToolName == name)))
                    throw new InvalidOperationException("New tools could not be loaded.");
            }
            var restored = await next.Agent.DeserializeSessionAsync(state, cancellationToken: token);
            lock (_lifecycleLock)
            {
                token.ThrowIfCancellationRequested();
                if (_resetting || generation != _generation) throw new InvalidOperationException();
                _parameters = new ChatEngineSessionStartRequest
                {
                    Configuration = configuration,
                    Agents = request.Agents,
                    RuntimeParticipant = request.RuntimeParticipant,
                    RuntimeReference = request.RuntimeReference,
                    RuntimeDefaultModel = request.RuntimeDefaultModel,
                    LaunchBehavior = request.LaunchBehavior,
                    RuntimeInputs = request.RuntimeInputs,
                    Overrides = request.Overrides with { McpServerBindings = bindings }
                };
                _activeSession = CreateActiveSession(_parameters);
                _directRuntimeDefinition = next;
                SetSteeringMonitor(next.SteeringDeliveryMonitor);
                _directAgent = next.Agent;
                _directSession = restored;
                _directAvailableModes = next.AvailableModes;
                _directFileAccessStore = next.FileAccessStore;
                _directFileAccessProfile = next.FileAccessProfile;
                _directFileMemoryStore = next.FileMemoryStore;
                _directCompaction = next.Compaction;
                _directSkills = next.Skills;
                _directSkillDiagnostics = next.SkillDiagnostics;
                _directBackgroundAgents = next.BackgroundAgents;
                _directToolMetadata = next.ToolSet.MetadataByName;
                next = null;
            }
            old.Dispose();
            message = "MCP connected for this chat: " + string.Join(", ", pending.Select(b => b.ServerName));
        }
        catch (Exception ex)
        {
            logger.LogWarning("MCP connection activation failed: {ErrorType}", ex.GetType().Name);
            message = "MCP activation failed; the registered connection is saved, but this chat is unchanged. Retry connecting.";
        }
        finally { next?.Dispose(); }
        if (generation == Interlocked.Read(ref _generation) && !_resetting)
        {
            await AddMessageAsync(new AppChatMessage(message, DateTime.Now, AppChatRole.System, agentName: "MCP Manager"));
            Notify(SessionStateChanged);
        }
    }
}
