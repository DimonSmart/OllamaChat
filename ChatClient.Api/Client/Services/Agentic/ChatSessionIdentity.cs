namespace ChatClient.Api.Client.Services.Agentic;

// Initialized before any session-scoped runtime service is resolved.
public sealed class ChatSessionIdentity
{
    public Guid? Id { get; internal set; }
}
