using ChatClient.Api.Services;

namespace ChatClient.Api.Client.Services.Agentic;

internal static class HumanInputTool
{
    internal const string Name = "ask_user";
    internal static async Task<object> AskAsync(ChatElicitationMailbox mailbox, string agentName, string question, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        token.ThrowIfCancellationRequested();
        var prompt = new McpElicitationPrompt(agentName, "form", question.Trim(), null, Name,
            [new McpElicitationField("answer", "Your answer", "string", null, true, false, [], null, null, null)]);
        var response = await mailbox.RequestAsync(prompt, token);
        token.ThrowIfCancellationRequested();
        if (response.Action == "cancel")
            throw new OperationCanceledException(token);
        if (response.Action == "accept" && response.Content?.TryGetValue("answer", out var answer) == true)
            return new { status = "Answered", answer = answer?.ToString() ?? string.Empty };
        return new { status = "Declined" };
    }
}
