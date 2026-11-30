using ChatClient.Api.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ChatClient.Api.Client.Services.Agentic;

public enum ChatSendResult { Completed, Busy, NotFound }

public sealed class ManagedChatSession
{
    internal ManagedChatSession(AsyncServiceScope scope)
    {
        Scope = scope;
        Runtime = scope.ServiceProvider.GetRequiredService<UnifiedAgentRuntimeChatSessionService>();
        View = new AgenticChatViewModelService(Runtime);
        Elicitation = scope.ServiceProvider.GetRequiredService<ChatElicitationMailbox>();
        Trace = scope.ServiceProvider.GetRequiredService<HarnessTraceSession>();
        Capture = scope.ServiceProvider.GetRequiredService<ContextCaptureStore>();
    }

    internal AsyncServiceScope Scope { get; }
    internal CancellationTokenSource Lifetime { get; } = new();
    internal object Gate { get; } = new();
    internal Task? Operation { get; set; }
    internal Task? Closing { get; set; }
    public Guid Id => Runtime.Id;
    public UnifiedAgentRuntimeChatSessionService Runtime { get; }
    public AgenticChatViewModelService View { get; }
    public ChatElicitationMailbox Elicitation { get; }
    public HarnessTraceSession Trace { get; }
    public ContextCaptureStore Capture { get; }
    public bool IsBusy
    {
        get { lock (Gate) return Operation is { IsCompleted: false } || Runtime.IsAnswering || Runtime.PendingToolApproval is not null; }
    }
}

public sealed class ChatManager(IServiceScopeFactory scopeFactory, ILogger<ChatManager> logger) : IHostedService, IAsyncDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, ManagedChatSession> sessions = [];
    private readonly Dictionary<Guid, Task<ManagedChatSession>> initializing = [];
    private bool stopping;
    private Task? shutdown;

    public IReadOnlyList<ManagedChatSession> GetSessions()
    {
        lock (gate) return sessions.Values.ToArray();
    }

    public ManagedChatSession? GetSession(Guid id)
    {
        lock (gate) return sessions.GetValueOrDefault(id);
    }

    public Task<ManagedChatSession> CreateAsync(ChatEngineSessionStartRequest request,
        CancellationToken cancellationToken = default, IProgress<ChatSessionStartProgress>? progress = null)
        => OpenAsync(Guid.NewGuid(), (session, token) => session.Runtime.StartAsync(request, token, progress), cancellationToken);

    public Task<ManagedChatSession> RestoreAsync(SavedChatDocument chat,
        CancellationToken cancellationToken = default, IProgress<ChatSessionRestoreProgress>? progress = null)
        => OpenAsync(chat.Id, (session, token) => session.Runtime.RestoreSavedChatAsync(chat, token, progress), cancellationToken);

    private Task<ManagedChatSession> OpenAsync(Guid id, Func<ManagedChatSession, CancellationToken, Task> initialize,
        CancellationToken cancellationToken)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(stopping, this);
            if (sessions.TryGetValue(id, out var existing)) return Task.FromResult(existing);
            if (initializing.TryGetValue(id, out var pending)) return pending;
            var task = Task.Run(() => InitializeAsync(id, initialize, cancellationToken));
            initializing.Add(id, task);
            return task;
        }
    }

    private async Task<ManagedChatSession> InitializeAsync(Guid id,
        Func<ManagedChatSession, CancellationToken, Task> initialize, CancellationToken cancellationToken)
    {
        var scope = scopeFactory.CreateAsyncScope();
        ManagedChatSession? session = null;
        try
        {
            scope.ServiceProvider.GetRequiredService<ChatSessionIdentity>().Id = id;
            session = new ManagedChatSession(scope);
            await initialize(session, cancellationToken).ConfigureAwait(false);
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(stopping, this);
                sessions.Add(id, session);
            }
            return session;
        }
        catch
        {
            if (session is not null)
            {
                await session.View.DisposeAsync();
                session.Lifetime.Dispose();
            }
            await scope.DisposeAsync();
            throw;
        }
        finally
        {
            lock (gate) initializing.Remove(id);
        }
    }

    public async Task<ChatSendResult> SendAsync(Guid id, string text, IReadOnlyList<AppChatMessageFile>? files = null,
        CancellationToken cancellationToken = default)
    {
        var session = GetSession(id);
        if (session is null) return ChatSendResult.NotFound;
        try
        {
            await RunAsync(session, token => session.Runtime.SendAsync(text, files, token), cancellationToken);
            return ChatSendResult.Completed;
        }
        catch (ChatSessionBusyException) { return ChatSendResult.Busy; }
        catch (ObjectDisposedException) when (session.Closing is not null) { return ChatSendResult.NotFound; }
    }

    public Task RunOnStartAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var session = GetSession(id) ?? throw new KeyNotFoundException("Chat session not found.");
        return RunAsync(session, session.Runtime.RunOnStartAsync, cancellationToken);
    }

    // Approval may resume an idle native run, or unblock an already executing tool call.
    public Task RespondToToolApprovalAsync(Guid id, ToolApprovalDecision decision)
    {
        var session = GetSession(id) ?? throw new KeyNotFoundException("Chat session not found.");
        lock (session.Gate)
        {
            ObjectDisposedException.ThrowIf(session.Closing is not null, session);
            if (session.Operation is { IsCompleted: false })
                return session.Runtime.RespondToToolApprovalAsync(decision, session.Lifetime.Token);
            return RunAsync(session, token => session.Runtime.RespondToToolApprovalAsync(decision, token), default, allowApproval: true);
        }
    }

    private static Task RunAsync(ManagedChatSession session, Func<CancellationToken, Task> run,
        CancellationToken cancellationToken, bool allowApproval = false)
    {
        lock (session.Gate)
        {
            ObjectDisposedException.ThrowIf(session.Closing is not null, session);
            if (session.Operation is { IsCompleted: false } || (!allowApproval && session.Runtime.PendingToolApproval is not null))
                throw new ChatSessionBusyException();
            var linked = CancellationTokenSource.CreateLinkedTokenSource(session.Lifetime.Token, cancellationToken);
            session.Operation = Task.Run(async () =>
            {
                using (linked) await run(linked.Token).ConfigureAwait(false);
            });
            return session.Operation;
        }
    }

    public async Task CancelAsync(Guid id)
    {
        if (GetSession(id) is { } session) await session.Runtime.CancelAsync();
    }

    public Task CloseAsync(Guid id)
    {
        lock (gate)
        {
            if (!sessions.TryGetValue(id, out var session)) return Task.CompletedTask;
            lock (session.Gate)
                return session.Closing ??= Task.Run(() => CloseCoreAsync(session));
        }
    }

    private async Task CloseCoreAsync(ManagedChatSession session)
    {
        try
        {
            session.Lifetime.Cancel();
            await session.Runtime.CancelAsync();
            if (session.Operation is { } operation)
                try { await operation; }
                catch (Exception ex) { logger.LogDebug(ex, "Chat operation ended during close."); }
        }
        finally
        {
            try
            {
                await session.View.DisposeAsync();
                await session.Scope.DisposeAsync();
            }
            finally
            {
                session.Lifetime.Dispose();
                lock (gate) sessions.Remove(session.Id);
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            stopping = true;
            return shutdown ??= Task.Run(ShutdownAsync);
        }
    }

    private async Task ShutdownAsync()
    {
        Task<ManagedChatSession>[] pending;
        Guid[] ids;
        lock (gate) { pending = initializing.Values.ToArray(); ids = sessions.Keys.ToArray(); }
        await Task.WhenAll(ids.Select(async id =>
        {
            try { await CloseAsync(id); }
            catch (Exception ex) { logger.LogError(ex, "Could not close chat {ChatId}.", id); }
        }).Concat(pending.Select(async task =>
        {
            try { await task; }
            catch (Exception ex) { logger.LogDebug(ex, "Chat initialization ended during shutdown."); }
        })));
    }

    public async ValueTask DisposeAsync() => await StopAsync(default);
}
