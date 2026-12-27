using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

#pragma warning disable MAAI001

namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>Exposes a small catalog through the native Harness context and loads the original functions in the active MEAI invocation only.</summary>
internal sealed class DynamicToolContextProvider(
    DynamicToolSelector selector,
    IReadOnlyList<AgenticRegisteredTool> candidates) : AIContextProvider
{
    internal const int InitialLimit = 6;
    internal const int SearchLimit = 4;
    internal const int RunLimit = 24;
    internal const string SearchName = "tool_search";

    internal static AgenticRegisteredTool[] Candidates(AgenticToolSet tools) =>
        tools.MetadataByName.Values.Where(tool => !tool.IsBuiltIn).ToArray();

    private readonly HashSet<string> candidateNames = candidates.Select(t => t.RegisteredName).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal void Configure(HarnessAgentOptions options)
    {
        var tools = options.ChatOptions?.Tools ?? throw new InvalidOperationException("Missing Harness tools.");
        if (tools.Any(t => string.Equals(t.Name, SearchName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Tool name '{SearchName}' is reserved when dynamic tool selection is enabled.");

        options.ChatOptions!.Tools = tools.Where(t => !candidateNames.Contains(t.Name)).ToList();
        options.ChatOptions.Tools.Add(AIFunctionFactory.Create(
            (string query, CancellationToken token) => SearchAsync(query, token), SearchName,
            "Find authorized MCP tools by purpose or exact name. Use concise English capability terms for English tool descriptions. Matching typed tools become available for normal calls."));
        options.ChatOptions.Instructions = (options.ChatOptions.Instructions ?? string.Empty) +
            "\nIf no available tool clearly matches the task, use tool_search with a concise capability query, not an unrelated tool. For English tool descriptions, search in English even if the user writes in another language. Use the newly available typed tool normally.";
        options.AIContextProviders = [.. (options.AIContextProviders ?? []), this];
    }

    protected override async ValueTask<AIContext> InvokingCoreAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        var input = context.AIContext;
        var request = AIAgent.CurrentRunContext?.RequestMessages?.LastOrDefault(m => m.Role == ChatRole.User && !string.IsNullOrWhiteSpace(m.Text));
        request ??= input.Messages?.LastOrDefault(m =>
            m.Role == ChatRole.User && m.GetAgentRequestMessageSourceType() != AgentRequestMessageSourceType.AIContextProvider &&
            !string.IsNullOrWhiteSpace(m.Text));
        IReadOnlyList<AgenticRegisteredTool> selected = string.IsNullOrWhiteSpace(request?.Text)
            ? [] : await selector.SelectAsync(request.Text, InitialLimit, cancellationToken);
        var tools = (input.Tools ?? []).ToList();
        foreach (var item in selected)
        {
            if (!tools.Any(t => string.Equals(t.Name, item.RegisteredName, StringComparison.OrdinalIgnoreCase)))
                tools.Add(item.Tool);
        }
        return new AIContext { Instructions = input.Instructions, Messages = input.Messages, Tools = tools };
    }

    private async Task<object> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var context = FunctionInvokingChatClient.CurrentContext
            ?? throw new InvalidOperationException("Tool search requires an active function invocation.");
        var selected = await selector.SelectAsync(query, SearchLimit, cancellationToken);
        var options = context.Options ?? throw new InvalidOperationException("Missing invocation options.");

        // Parallel search calls must merge rather than overwrite each other's available tools.
        lock (options)
        {
            var tools = (options.Tools ?? []).ToList();
            var count = tools.Count(t => candidateNames.Contains(t.Name));
            List<string> available = [];
            foreach (var item in selected)
            {
                if (tools.Any(t => string.Equals(t.Name, item.RegisteredName, StringComparison.OrdinalIgnoreCase)))
                {
                    available.Add(item.RegisteredName);
                    continue;
                }
                if (count >= RunLimit)
                    break;
                tools.Add(item.Tool);
                count++;
                available.Add(item.RegisteredName);
            }
            options.Tools = tools;
            return new
            {
                availableTools = available,
                limitReached = count >= RunLimit,
                message = available.Count == 0 ? "No matching tools were loaded. Try a more specific query." : "Use the available typed tools normally."
            };
        }
    }
}
