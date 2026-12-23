using ChatClient.Api.Client.Components;
using ChatClient.Api.Client.Services;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Client.ViewModels;
using ChatClient.Api.Services;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;

namespace ChatClient.Api.Client.Pages;

public abstract class AgenticChatPageBase : ComponentBase, IAsyncDisposable
{
    protected const int UpdateIntervalMs = 500;

    protected bool isLLMAnswering { get; set; }
    protected bool isLoadingInitialData = true;
    protected bool chatStarted = false;
    protected UserSettings userSettings = new();
    protected AgenticChatSession? chatSessionView;

    [Inject]
    protected IJSRuntime JSRuntime { get; set; } = null!;

    [Inject]
    protected NavigationManager NavigationManager { get; set; } = null!;

    [Inject]
    protected IDialogService DialogService { get; set; } = null!;

    [Inject]
    protected ChatManager ChatManager { get; set; } = null!;

    [Inject]
    protected ChatSelection ChatSelection { get; set; } = null!;

    protected ManagedChatSession? SelectedSession { get; private set; }
    protected UnifiedAgentRuntimeChatSessionService ChatService => SelectedSession!.Runtime;
    protected AgenticChatViewModelService ChatViewModelService => SelectedSession!.View;

    [Inject]
    protected IAgentTemplateService AgentService { get; set; } = null!;

    [Inject]
    protected IUserSettingsService UserSettingsService { get; set; } = null!;

    [Inject]
    protected ISnackbar Snackbar { get; set; } = null!;

    [Inject]
    protected ILoggerFactory LoggerFactory { get; set; } = null!;

    protected ILogger Logger => _logger ??= LoggerFactory.CreateLogger(GetType());

    private ILogger? _logger;
    private StreamingDebouncer _renderDebouncer = null!;
    private Func<AppChatMessageViewModel, Task>? _messageAddedHandler;
    private Func<AppChatMessageViewModel, MessageUpdateOptions, Task>? _messageUpdatedHandler;
    private Action? _sessionStateChangedHandler;
    private CancellationTokenSource? observerLifetime;
    private bool disposed;
    private Guid? showingElicitation;
    private Guid? deferredElicitation;
    protected bool HasPendingElicitation => SelectedSession?.Elicitation.Pending.Count > 0;
    protected Task ReviewElicitationAsync()
    {
        deferredElicitation = null;
        return ShowPendingElicitationAsync();
    }

    protected virtual bool CanSendMessages => true;

    protected virtual string ElicitationLogContext => "agentic chat";

    protected virtual AgentDefinitionReference? CurrentRuntimeReference => null;

    protected virtual Task OnBeforeInitialLoadAsync() => Task.CompletedTask;

    protected virtual Task OnParametersSetCoreAsync() => Task.CompletedTask;

    protected virtual Task OnChatResetCoreAsync() => Task.CompletedTask;

    protected abstract Task LoadAgentsAsync();

    protected abstract Task LoadUserSettingsAsync();

    protected override async Task OnInitializedAsync()
    {
        isLoadingInitialData = true;
        StateHasChanged();

        await OnBeforeInitialLoadAsync();

        _renderDebouncer = new StreamingDebouncer(UpdateIntervalMs, () => InvokeAsync(StateHasChanged));
        ChatSelection.Changed += OnSelectionChanged;
        AttachSelectedSession();
        await LoadAgentsAsync();
        await LoadUserSettingsAsync();

        isLoadingInitialData = false;
        StateHasChanged();
    }

    protected void AttachSelectedSession()
    {
        if (disposed || ReferenceEquals(SelectedSession, ChatSelection.Current))
            return;

        DetachSession();
        SelectedSession = ChatSelection.Current;
        chatStarted = SelectedSession?.Runtime.HasActiveSession == true;
        isLLMAnswering = SelectedSession?.Runtime.IsAnswering == true;
        if (SelectedSession is not { } session)
            return;

        observerLifetime = new CancellationTokenSource();
        _messageAddedHandler = message =>
        {
            _ = DispatchObserverAsync(() => ReferenceEquals(SelectedSession, session) && !disposed
                ? OnMessageAddedAsync(message) : Task.CompletedTask);
            return Task.CompletedTask;
        };
        _messageUpdatedHandler = (message, options) =>
        {
            _ = DispatchObserverAsync(() => ReferenceEquals(SelectedSession, session) && !disposed
                ? OnMessageUpdatedAsync(message, options) : Task.CompletedTask);
            return Task.CompletedTask;
        };
        _sessionStateChangedHandler = () => _ = InvokeAsync(() =>
        {
            if (ReferenceEquals(SelectedSession, session) && !disposed)
                StateHasChanged();
        });
        session.View.AnsweringStateChanged += OnAnsweringStateChanged;
        session.View.MessageAdded += _messageAddedHandler;
        session.View.MessageUpdated += _messageUpdatedHandler;
        session.View.SessionStateChanged += _sessionStateChangedHandler;
        session.Runtime.PersistenceFailed += OnPersistenceFailed;
        session.Elicitation.Changed += OnElicitationChanged;
        if (session.Elicitation.Pending.Count != 0)
            OnElicitationChanged();
    }

    private async Task DispatchObserverAsync(Func<Task> callback)
    {
        if (disposed)
            return;
        try
        {
            await InvokeAsync(callback);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Chat UI observer disconnected.");
        }
    }

    private void OnSelectionChanged() => _ = DispatchObserverAsync(async () =>
    {
        if (disposed || ReferenceEquals(SelectedSession, ChatSelection.Current))
            return;
        AttachSelectedSession();
        await OnChatResetCoreAsync();
        StateHasChanged();
    });

    private void DetachSession()
    {
        if (SelectedSession is { } session)
        {
            session.View.AnsweringStateChanged -= OnAnsweringStateChanged;
            session.View.MessageAdded -= _messageAddedHandler;
            session.View.MessageUpdated -= _messageUpdatedHandler;
            session.View.SessionStateChanged -= _sessionStateChangedHandler;
            session.Runtime.PersistenceFailed -= OnPersistenceFailed;
            session.Elicitation.Changed -= OnElicitationChanged;
        }
        SelectedSession = null;
        showingElicitation = null;
        deferredElicitation = null;
        observerLifetime?.Cancel();
        observerLifetime?.Dispose();
        observerLifetime = null;
    }

    private void OnPersistenceFailed() => _ = DispatchObserverAsync(() =>
    {
        if (!disposed)
            Snackbar.Add("Could not save chat. Check the saved chat storage.", Severity.Warning);
        return Task.CompletedTask;
    });

    private void OnElicitationChanged() => _ = DispatchObserverAsync(async () =>
    {
        StateHasChanged();
        await ShowPendingElicitationAsync();
    });

    private async Task ShowPendingElicitationAsync()
    {
        if (disposed || SelectedSession is not { } session || observerLifetime is null || showingElicitation is not null)
            return;
        var pending = session.Elicitation.Pending.FirstOrDefault();
        if (pending is null || pending.Id == deferredElicitation)
            return;
        showingElicitation = pending.Id;
        using var token = CancellationTokenSource.CreateLinkedTokenSource(observerLifetime.Token, pending.CancellationToken);
        try
        {
            var response = await HandleElicitationAsync(pending.Prompt, token.Token);
            if (!token.IsCancellationRequested && ReferenceEquals(SelectedSession, session))
            {
                if (response is not null)
                    session.Elicitation.Respond(pending.Id, response);
                else
                    deferredElicitation = pending.Id;
            }
        }
        finally
        {
            if (showingElicitation == pending.Id)
            {
                showingElicitation = null;
                if (session.Elicitation.Pending.Any(request => request.Id != pending.Id))
                    OnElicitationChanged();
            }
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        await OnParametersSetCoreAsync();
    }

    protected virtual void OnAnsweringStateChanged(bool answering)
    {
        _ = DispatchObserverAsync(() =>
        {
            if (!disposed)
            {
                isLLMAnswering = SelectedSession?.Runtime.IsAnswering == true;
                StateHasChanged();
            }
            return Task.CompletedTask;
        });
    }

    protected virtual async Task OnMessageAddedAsync(AppChatMessageViewModel message)
    {
        StateHasChanged();
        await ScrollToBottomAsync();
    }

    protected virtual Task OnMessageUpdatedAsync(AppChatMessageViewModel message, MessageUpdateOptions options) =>
        _renderDebouncer.TriggerAsync(options);

    protected async Task SendChatMessageAsync(ManagedChatSession session, (string text, IReadOnlyList<AppChatMessageFile> files) messageData)
    {
        if (string.IsNullOrWhiteSpace(messageData.text) || session.IsClosing || !session.Runtime.HasActiveSession)
            return;
        // A deliberate send returns to the current conversation, even if the
        // user had expanded a previous tool call or scrolled to an old message.
        if (!disposed && ReferenceEquals(SelectedSession, session) && !session.IsBusy)
            await ScrollToBottomAsync(resume: true);
        var result = await ChatManager.SendAsync(session.Id, messageData.text.Trim(), messageData.files);
        if (!disposed && result == ChatSendResult.Busy)
            Snackbar.Add("Chat is already running.", Severity.Warning);
        if (!disposed && ReferenceEquals(SelectedSession, session))
            await ScrollToBottomAsync();
    }

    protected async Task<bool> SteerChatMessageAsync(ManagedChatSession session, string text, Guid runId)
    {
        try
        {
            var result = await session.Runtime.SubmitSteeringAsync(text, runId, Guid.NewGuid());
            if (!result.Accepted)
            {
                Snackbar.Add(result.Error ?? "Steering was not accepted.", Severity.Warning);
                return false;
            }

            if (!disposed && ReferenceEquals(SelectedSession, session))
                await ScrollToBottomAsync(resume: true);
            return true;
        }
        catch (Exception ex)
        {
            Snackbar.Add($"Could not send Steering: {ex.Message}", Severity.Error);
            return false;
        }
    }

    protected Task ScrollToBottomAsync(bool resume = false) =>
        chatSessionView?.ScrollToBottomAsync(resume) ?? Task.CompletedTask;

    protected Task Cancel(ManagedChatSession session) => ChatManager.CancelAsync(session.Id);

    protected async Task SetAgentModeAsync(ManagedChatSession session, string mode)
    {
        try
        {
            await session.Runtime.SetAgentModeAsync(mode);
        }
        catch (Exception ex)
        {
            Snackbar.Add($"Could not switch agent mode: {ex.Message}", Severity.Error);
        }
    }

    protected async Task SetFileAccessWorkspaceAsync(ManagedChatSession session, string workspace)
    {
        try
        { await session.Runtime.SetFileAccessWorkspaceAsync(workspace); }
        catch (Exception ex) { Snackbar.Add($"Could not change workspace: {ex.Message}", Severity.Error); }
    }

    protected async Task ViewFileMemoryAsync(ManagedChatSession session, string name)
    {
        try
        {
            var content = await session.Runtime.ReadFileMemoryAsync(name);
            if (content is not null)
                await JSRuntime.InvokeVoidAsync("alert", $"File Memory — {name}\n\n{content}");
        }
        catch (Exception ex) { Snackbar.Add($"Could not read file memory: {ex.Message}", Severity.Error); }
    }

    protected async Task ClearFileMemoryAsync(ManagedChatSession session)
    {
        var confirmed = await JSRuntime.InvokeAsync<bool>("confirm", "Delete all File Memory entries for the current session?");
        if (!confirmed)
            return;
        try
        { await session.Runtime.ClearFileMemoryAsync(); }
        catch (Exception ex) { Snackbar.Add($"Could not clear file memory: {ex.Message}", Severity.Error); }
    }

    protected async Task RespondToToolApprovalAsync(ManagedChatSession session, ToolApprovalDecision decision)
    {
        try
        {
            if (session.IsClosing || !ReferenceEquals(SelectedSession, session))
                return;
            await ChatManager.RespondToToolApprovalAsync(session.Id, decision);
            if (!disposed && ReferenceEquals(SelectedSession, session))
                await ScrollToBottomAsync();
        }
        catch (Exception ex)
        {
            Snackbar.Add($"Could not respond to tool approval: {ex.Message}", Severity.Error);
        }
    }

    protected Task CopyChatAsync(ManagedChatSession session, ChatFormat format)
    {
        var text = ChatTranscriptFormatter.Format(session.View.Messages, format);
        return JSRuntime.InvokeVoidAsync("copyText", text).AsTask();
    }

    private async Task<McpElicitationResponse?> HandleElicitationAsync(
        McpElicitationPrompt prompt,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var parameters = new DialogParameters
            {
                ["Prompt"] = prompt,
                ["AllowDefer"] = true
            };
            var options = new DialogOptions
            {
                MaxWidth = MaxWidth.Small,
                FullWidth = true,
                BackdropClick = false,
                CloseOnEscapeKey = true,
                CloseButton = true
            };

            IDialogReference? dialog = null;
            await InvokeAsync(async () =>
            {
                dialog = await DialogService.ShowAsync<McpElicitationDialog>(
                    prompt.ElicitationId == "ask_user" ? "User input required" : $"MCP input: {prompt.ServerName}",
                    parameters,
                    options);
            });

            if (dialog is null)
                return null;

            Logger.LogInformation(
                "Elicitation dialog opened in {Context}. Server: {ServerName}. Mode: {Mode}. Fields: {FieldCount}.",
                ElicitationLogContext,
                prompt.ServerName,
                prompt.Mode,
                prompt.Fields.Count);

            using var registration = cancellationToken.Register(() =>
            {
                _ = InvokeAsync(() => dialog.Close(DialogResult.Ok(McpElicitationResponse.Cancel)));
            });

            var result = await dialog.Result.WaitAsync(cancellationToken);
            if (result?.Canceled != false)
            {
                Logger.LogInformation(
                    "Elicitation dialog closed in {Context} with cancel. Server: {ServerName}.",
                    ElicitationLogContext,
                    prompt.ServerName);
                return null;
            }

            if (result.Data is string marker && marker == "defer")
                return null;
            var response = result.Data as McpElicitationResponse ?? McpElicitationResponse.Cancel;
            Logger.LogInformation(
                "Elicitation dialog completed in {Context}. Server: {ServerName}. Action: {Action}.",
                ElicitationLogContext,
                prompt.ServerName,
                response.Action);
            return response;
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation(
                "Elicitation dialog canceled by token in {Context}. Server: {ServerName}.",
                ElicitationLogContext,
                prompt.ServerName);
            return null;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to render elicitation dialog in {Context}.", ElicitationLogContext);
            if (!disposed)
                Snackbar.Add($"Failed to handle MCP user prompt: {ex.Message}", Severity.Warning);
            return null;
        }
    }

    public virtual ValueTask DisposeAsync()
    {
        disposed = true;
        ChatSelection.Changed -= OnSelectionChanged;
        DetachSession();
        return ValueTask.CompletedTask;
    }
}
