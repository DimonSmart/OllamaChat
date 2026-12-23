using ChatClient.Api.Client.ViewModels;
using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Client.Services.Agentic;

public sealed class AgenticChatViewModelService : IAgenticChatViewModelService, IAsyncDisposable
{
    private readonly IChatEngineSessionService _chatService;
    private readonly List<AppChatMessageViewModel> _messages = [];
    private readonly object _messagesGate = new();
    private readonly Action<bool> _answeringStateChangedHandler;
    private readonly Action _chatResetHandler;
    private readonly Func<IAppChatMessage, Task> _messageAddedHandler;
    private readonly Func<IAppChatMessage, bool, Task> _messageUpdatedHandler;
    private readonly Action _sessionStateChangedHandler;
    private long _sessionStateGeneration;

    public IReadOnlyList<AppChatMessageViewModel> Messages { get { lock (_messagesGate) return _messages.ToArray(); } }
    public DateTime? LastMessageTimeUtc { get { lock (_messagesGate) return _messages.LastOrDefault()?.MsgDateTime.ToUniversalTime(); } }

    public event Action<bool>? AnsweringStateChanged;
    public event Action? ChatReset;
    public event Action? SessionStateChanged;
    public event Func<AppChatMessageViewModel, Task>? MessageAdded;
    public event Func<AppChatMessageViewModel, MessageUpdateOptions, Task>? MessageUpdated;

    public bool IsAnswering => _chatService.IsAnswering;
    public AgentSessionStateViewModel? SessionState { get; private set; }

    public AgenticChatViewModelService(IChatEngineSessionService chatService)
    {
        _chatService = chatService;

        _answeringStateChangedHandler = isAnswering => _ = OnAnsweringStateChanged(isAnswering);
        _chatResetHandler = OnChatReset;
        _messageAddedHandler = OnMessageAdded;
        _messageUpdatedHandler = OnMessageUpdated;
        _sessionStateChangedHandler = OnSessionStateChanged;

        _chatService.AnsweringStateChanged += _answeringStateChangedHandler;
        _chatService.ChatReset += _chatResetHandler;
        _chatService.MessageAdded += _messageAddedHandler;
        _chatService.MessageUpdated += _messageUpdatedHandler;
        _chatService.SessionStateChanged += _sessionStateChangedHandler;

        SynchronizeMessages();
    }

    private async Task OnMessageAdded(IAppChatMessage domainMessage)
    {
        AppChatMessageViewModel viewModel;
        bool existing;
        lock (_messagesGate)
        {
            var previous = _messages.FirstOrDefault(m => m.Id == domainMessage.Id);
            existing = previous is not null;
            if (previous is not null)
            {
                viewModel = previous;
                viewModel.UpdateFromDomainModel(domainMessage);
            }
            else
            {
                viewModel = AppChatMessageViewModel.CreateFromDomainModel(domainMessage);
                _messages.Add(viewModel);
            }
        }
        if (existing)
            await NotifyAsync(MessageUpdated, handler => handler(viewModel, new MessageUpdateOptions(true)));
        else
            await NotifyAsync(MessageAdded, handler => handler(viewModel));
    }

    private async Task OnAnsweringStateChanged(bool isAnswering)
    {
        AppChatMessageViewModel[] changed = [];
        if (!isAnswering)
        {
            lock (_messagesGate)
            {
                changed = _messages.Where(m => m.IsStreaming).ToArray();
                foreach (var message in changed)
                    message.IsStreaming = false;
            }
        }
        Notify(AnsweringStateChanged, handler => handler(isAnswering));
        foreach (var message in changed)
            await NotifyAsync(MessageUpdated, handler => handler(message, new MessageUpdateOptions(true)));
    }

    private void OnChatReset()
    {
        Interlocked.Increment(ref _sessionStateGeneration);
        SynchronizeMessages();
        SessionState = null;
        Notify(ChatReset, handler => handler());
        Notify(SessionStateChanged, handler => handler());
    }

    private void SynchronizeMessages()
    {
        lock (_messagesGate)
        {
            _messages.Clear();
            _messages.AddRange(_chatService.Messages.Select(AppChatMessageViewModel.CreateFromDomainModel));
        }
    }

    private void OnSessionStateChanged()
    {
        var generation = Interlocked.Increment(ref _sessionStateGeneration);
        _ = RefreshSessionStateAsync(generation);
    }

    private async Task RefreshSessionStateAsync(long generation)
    {
        try
        {
            var sessionState = await _chatService.GetSessionStateAsync();
            if (generation != Interlocked.Read(ref _sessionStateGeneration))
                return;
            SessionState = sessionState;
            Notify(SessionStateChanged, handler => handler());
        }
        catch { /* A diagnostic projection cannot interrupt the runtime. */ }
    }

    private async Task OnMessageUpdated(IAppChatMessage domainMessage, bool forceRender)
    {
        AppChatMessageViewModel? existing;
        lock (_messagesGate)
        {
            existing = _messages.FirstOrDefault(m => m.Id == domainMessage.Id);
            existing?.UpdateFromDomainModel(domainMessage);
        }
        if (existing is not null)
            await NotifyAsync(MessageUpdated, handler => handler(existing, new MessageUpdateOptions(forceRender)));
    }

    private static void Notify<T>(T? handlers, Action<T> invoke) where T : Delegate
    {
        if (handlers is null)
            return;
        foreach (T handler in handlers.GetInvocationList())
            try
            {
                invoke(handler);
            }
            catch
            {
                /* A view observer cannot interrupt the runtime. */
            }
    }

    private static async Task NotifyAsync<T>(T? handlers, Func<T, Task> invoke) where T : Delegate
    {
        if (handlers is null)
            return;
        foreach (T handler in handlers.GetInvocationList())
            try
            {
                await invoke(handler);
            }
            catch
            {
                /* A disconnected view is not a runtime failure. */
            }
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref _sessionStateGeneration);
        _chatService.AnsweringStateChanged -= _answeringStateChangedHandler;
        _chatService.ChatReset -= _chatResetHandler;
        _chatService.MessageAdded -= _messageAddedHandler;
        _chatService.MessageUpdated -= _messageUpdatedHandler;
        _chatService.SessionStateChanged -= _sessionStateChangedHandler;
        return ValueTask.CompletedTask;
    }
}
