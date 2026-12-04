using ChatClient.Api.Services;

namespace ChatClient.Api.Client.Services.Agentic;

public sealed record PendingChatElicitation(Guid Id, McpElicitationPrompt Prompt, CancellationToken CancellationToken);

/// <summary>Session-owned user requests survive removal of the UI observer.</summary>
public sealed class ChatElicitationMailbox : IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, (PendingChatElicitation Request, TaskCompletionSource<McpElicitationResponse> Reply)> pending = [];
    private bool closed;
    public event Action? Changed;

    public IReadOnlyList<PendingChatElicitation> Pending
    {
        get { lock (gate) return pending.Values.Select(x => x.Request).ToArray(); }
    }

    public async Task<McpElicitationResponse> RequestAsync(McpElicitationPrompt prompt, CancellationToken token)
    {
        using var requestLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var request = new PendingChatElicitation(Guid.NewGuid(), prompt, requestLifetime.Token);
        var reply = new TaskCompletionSource<McpElicitationResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (closed)
                return McpElicitationResponse.Cancel;
            pending.Add(request.Id, (request, reply));
        }
        Notify();
        try
        {
            return await reply.Task.WaitAsync(token);
        }
        finally
        {
            lock (gate)
                pending.Remove(request.Id);
            try
            {
                await requestLifetime.CancelAsync();
            }
            finally
            {
                Notify();
            }
        }
    }

    public bool Respond(Guid id, McpElicitationResponse response)
    {
        lock (gate)
            return pending.TryGetValue(id, out var entry) && entry.Reply.TrySetResult(response);
    }

    public void CancelPending()
    {
        lock (gate)
            foreach (var entry in pending.Values)
                entry.Reply.TrySetResult(McpElicitationResponse.Cancel);
    }

    public void Dispose()
    {
        lock (gate)
        {
            closed = true;
            CancelPending();
        }
    }

    private void Notify()
    {
        if (Changed is { } handlers)
            foreach (Action handler in handlers.GetInvocationList())
                try
                {
                    handler();
                }
                catch
                {
                    /* An observer cannot terminate the request. */
                }
    }
}
