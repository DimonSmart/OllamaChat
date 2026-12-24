using ChatClient.Api.Client.Services.Agentic;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;

namespace ChatClient.Api.Services.BuiltIn;

[McpServerToolType]
public sealed class BuiltInChatContextMcpServerTools
{
    public static IBuiltInMcpServerDescriptor Descriptor { get; } = new BuiltInMcpServerDescriptor(
        Guid.Parse("47d229a5-43bc-4f41-9f60-de3093659a19"),
        "built-in-chat-context", "Built-in Chat Context MCP Server",
        "Mark and rewind the calling direct chat's model context. Newer input is reported; rewind is an explicit choice and does not undo external actions.",
        typeof(BuiltInChatContextMcpServerTools));

    [McpServerTool(Name = "mark", UseStructuredContent = true)]
    [Description("Request a named context mark at the successful end of this turn. An existing name is replaced. End the turn to commit it.")]
    public static CallToolResult Mark(ChatManager manager, ChatSessionIdentity identity,
        [Description("Short name, such as watch-build.")] string name) =>
        Apply(manager, identity, runtime => runtime.RequestContextOperation(ChatContextOperationKind.Mark, name));

    [McpServerTool(Name = "rewind", UseStructuredContent = true)]
    [Description("Return the model context to a mark after this turn ends. Does not undo tools, schedules or other external effects. Newer messages may be omitted from model context; inspect list_marks first and keep important instructions. Concurrent input after the request prevents application. End the turn after requesting.")]
    public static CallToolResult Rewind(ChatManager manager, ChatSessionIdentity identity, string name) =>
        Apply(manager, identity, runtime => runtime.RequestContextOperation(ChatContextOperationKind.Rewind, name));

    [McpServerTool(Name = "list_marks", ReadOnly = true, UseStructuredContent = true)]
    [Description("List marks for this chat, their successful GOTO counts, and whether input arrived after each mark. Does not return private session snapshots.")]
    public static CallToolResult List(ChatManager manager, ChatSessionIdentity identity)
    {
        try
        {
            var runtime = Caller(manager, identity);
            return Result(new { marks = runtime.ListContextMarks() });
        }
        catch (InvalidOperationException ex) { return Error(ex.Message); }
    }

    private static CallToolResult Apply(ChatManager manager, ChatSessionIdentity identity,
        Func<UnifiedAgentRuntimeChatSessionService, ChatContextOperation> action)
    {
        try
        {
            var operation = action(Caller(manager, identity));
            return operation.Kind == ChatContextOperationKind.Rewind
                ? Result(new { status = "Pending", name = operation.Name, gotoCount = operation.GotoCount, message = "GOTO count is the current committed count. Applied only after a stable successful turn." })
                : Result(new { status = "Pending", name = operation.Name, message = "Applied only after a stable successful turn." });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return Error(ex.Message); }
    }

    private static UnifiedAgentRuntimeChatSessionService Caller(ChatManager manager, ChatSessionIdentity identity) =>
        identity.Id is Guid id && manager.GetSession(id) is { } chat && !chat.IsClosing
            ? chat.Runtime : throw new InvalidOperationException("An open calling chat is required.");

    private static CallToolResult Result(object result) => new()
    {
        Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result) }],
        StructuredContent = JsonSerializer.SerializeToElement(result)
    };

    private static CallToolResult Error(string message) => new()
    {
        IsError = true, Content = [new TextContentBlock { Text = message }]
    };
}
