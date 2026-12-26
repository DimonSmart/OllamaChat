#pragma warning disable MAAI001
using Microsoft.Agents.AI;

namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>A direct chat's native session and its owning runtime are replaced together.</summary>
internal sealed record DirectConversation(
    HarnessAgentRuntimeDefinition Runtime,
    AgentSession? Session,
    string RuntimeAgentId);
