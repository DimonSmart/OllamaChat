using Microsoft.Extensions.AI;
using ChatClient.Application.Services.Sandbox;
using ChatClient.Domain.Models;

namespace ChatClient.Application.Services.Agentic;

public sealed class ChatEngineOrchestrationRequest
{
    public required AgentExecutionSpec Agent { get; init; }

    public required ServerModel ResolvedModel { get; init; }

    public required AppChatConfiguration Configuration { get; init; }

    public required IReadOnlyList<ChatMessage> Messages { get; init; }

    public required string UserMessage { get; init; }

    public IReadOnlyList<AppChatMessageFile> Files { get; init; } = [];

    public AgentSessionRuntimeResources RuntimeResources { get; init; } = new();

    public string? RagTurnId { get; init; }
}
