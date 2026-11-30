namespace ChatClient.Api.Client.Services.Agentic;

// The existing single-chat UI selects one session; selection is not runtime ownership.
public sealed class ChatSelection
{
    private readonly object gate = new();
    private ManagedChatSession? current;

    public ChatSelection(ChatManager manager) => manager.SessionClosed += OnSessionClosed;

    public ManagedChatSession? Current { get { lock (gate) return current; } }
    public event Action? Changed;

    private void OnSessionClosed(ManagedChatSession session)
    {
        lock (gate)
        {
            if (!ReferenceEquals(current, session)) return;
            current = null;
        }
        Notify();
    }

    public void Select(ManagedChatSession? session)
    {
        lock (gate)
        {
            if (session?.IsClosing == true) return;
            if (ReferenceEquals(current, session)) return;
            current = session;
        }
        Notify();
    }

    private void Notify()
    {
        if (Changed is { } handlers)
            foreach (Action handler in handlers.GetInvocationList())
                try { handler(); } catch { /* A disconnected view is not a session failure. */ }
    }
}
