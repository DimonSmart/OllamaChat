namespace ChatClient.Api.Client.Services.Agentic;

// Initialized before any session-scoped runtime service is resolved.
public sealed class ChatSessionIdentity
{
    public Guid? Id { get; internal set; }
    internal SavedChatAddress? SavedAddress { get; set; }
}

internal sealed record SavedChatAddress(Guid Id, string StorageRoot);
