namespace ChatClient.Api.Client.Services.Agentic;

// The existing single-chat UI selects one session; selection is not runtime ownership.
public sealed class ChatSelection
{
    public ChatSelection(ChatManager manager) => manager.SessionClosed += OnSessionClosed;

    public ManagedChatSession? Current { get; private set; }

    private void OnSessionClosed(Guid id)
    {
        if (Current?.Id == id) Select(null);
    }
    public event Action? Changed;

    public void Select(ManagedChatSession? session)
    {
        if (ReferenceEquals(Current, session)) return;
        Current = session;
        if (Changed is { } handlers)
            foreach (Action handler in handlers.GetInvocationList())
                try { handler(); } catch { /* A disconnected view is not a session failure. */ }
    }
}
