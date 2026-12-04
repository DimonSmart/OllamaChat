using ChatClient.Api.Client.Services.Agentic;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace ChatClient.Api.Services.BuiltIn;

[McpServerToolType]
public sealed class BuiltInUserInteractionMcpServerTools
{
    public static IBuiltInMcpServerDescriptor Descriptor { get; } = new BuiltInMcpServerDescriptor(
        id: Guid.Parse("53d7a1ab-83b8-48bc-94eb-631772d2f3dd"),
        key: "built-in-user-interaction",
        name: "Built-in User Interaction MCP Server",
        description: "Requests information from the human user in the calling chat.",
        toolType: typeof(BuiltInUserInteractionMcpServerTools));

    [McpServerTool(Name = HumanInputTool.Name, UseStructuredContent = true)]
    [Description("Ask the human user for information required to continue the current task. This user input request waits until the user answers or declines. Continue the original task after the response. Use this tool instead of ending with a blocking clarification question; do not ask for information already available.")]
    public static Task<object> AskUserAsync(
        ChatManager manager,
        ChatSessionIdentity identity,
        [Description("The question to display to the user.")] string question,
        CancellationToken cancellationToken = default)
    {
        if (identity.Id is not Guid chatId || manager.GetSession(chatId) is not { IsClosing: false } session)
            throw new InvalidOperationException("ask_user requires an open interactive chat.");

        var agentName = session.Runtime.Agents.Count() == 1
            ? session.Runtime.Agents.First().AgentName
            : session.Title;
        return HumanInputTool.AskAsync(session.Elicitation, agentName, question, cancellationToken);
    }
}
