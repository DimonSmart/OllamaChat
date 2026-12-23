namespace ChatClient.Api.Client.Layout;

internal static class ChatRoutes
{
    internal static bool IsChat(Uri uri) =>
        uri.AbsolutePath.TrimEnd('/').ToLowerInvariant() is "" or "/chat" or "/chat-agentic" or "/chats";
}
