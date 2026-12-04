using ChatClient.Api.Services;
using Microsoft.Extensions.AI;

namespace ChatClient.Api.Client.Services.Agentic;

internal static class HumanInputTool
{
    internal const string Name = "ask_user";
    internal const string Instructions = """
        When you need information from the human user to continue the current task, use the ask_user tool.
        Do not finish the current task with a clarification question when you intend to continue after receiving the answer.
        After receiving the answer, continue the original task.
        Do not ask questions unnecessarily if the required information is already available or the task can be completed without it.
        When delegating work, use wait_for_response with waitForCompletion=true if you need the other agent to finish before proceeding.
        """;

    internal static AgenticToolSet Add(AgenticToolSet existing, ChatElicitationMailbox mailbox, string agentName)
    {
        var function = AIFunctionFactory.Create(
            (string question, CancellationToken cancellationToken) => AskAsync(mailbox, agentName, question, cancellationToken),
            new AIFunctionFactoryOptions
            {
                Name = Name,
                Description = "Ask the human user for information required to continue the current task. Execution pauses until the user responds. The response is returned as the tool result. Use this tool instead of ending your response with a question when the answer is necessary to continue."
            });
        var metadata = existing.MetadataByName.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        metadata[Name] = new AgenticRegisteredTool(Name, agentName, Name, "system", null, true, function);
        return new AgenticToolSet([.. existing.Tools.Where(tool => !string.Equals(tool.Name, Name, StringComparison.OrdinalIgnoreCase)), function], metadata);
    }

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
