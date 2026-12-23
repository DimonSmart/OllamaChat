namespace ChatClient.Api.Client.Services;

/// <summary>Attention signal for other chats, visible even with all navigation hidden.</summary>
public readonly record struct ChatSidebarAttention(int Waiting, int Errors, int Completed)
{
    public int Total => Waiting + Errors + Completed;
    public string CssClass => Errors > 0 ? "chat-attention-error" : Waiting > 0 ? "chat-attention-warning" : "chat-attention-complete";
    public string Description => Total == 0 ? "No other chats require attention" :
        $"{Waiting} waiting for input, {Errors} with errors, {Completed} completed in background";
}
