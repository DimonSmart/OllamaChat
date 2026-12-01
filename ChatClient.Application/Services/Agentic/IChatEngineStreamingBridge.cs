using ChatClient.Domain.Models;

namespace ChatClient.Application.Services.Agentic;

public interface IChatEngineStreamingBridge
{
    StreamingAppChatMessage Create(string? agentId, string? agentName);

    void Append(StreamingAppChatMessage message, string content);

    AppChatMessage Complete(StreamingAppChatMessage message);

    AppChatMessage Complete(
        StreamingAppChatMessage message,
        string finalContent,
        string? statistics = null,
        ChatRunUsage? usage = null);

    AppChatMessage Cancel(StreamingAppChatMessage message);
}
