using System.Text.Json;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Client.Services;

/// <summary>Presentation only: preserve the original MCP payload for diagnostics.</summary>
public sealed record ToolCallPresentation(string Title, string? Summary, string Request, string? Response, bool IsDelegation)
{
    public static ToolCallPresentation From(ToolInvocationViewState call)
    {
        var name = FriendlyToolName(call.OriginalName);
        var isChat = IsChatManagement(call);
        var isMath = call.ServerName.Contains("Math", StringComparison.OrdinalIgnoreCase) && name == "evaluate_expression";
        var args = Parse(call.Arguments);
        var result = ExtractPayload(Parse(call.Result));
        var title = isMath ? "Calculator" : isChat ? name switch
        {
            "list_agents" => "Find agents",
            "list_chats" => "Find chats",
            "create_chat" => "Create chat",
            "send_message" => "Send task",
            "wait_for_response" => "Wait for chat",
            "get_chat_status" => "Check chat status",
            "get_chat_result" => "Get chat result",
            "close_chat" => "Close chat",
            "cancel_run" => "Cancel chat run",
            _ => Humanize(name)
        } : Humanize(name);
        string? summary = null;
        string? response = null;
        string request = Format(args) ?? call.Arguments;
        if (isMath)
        {
            var expression = Read(args, "expression");
            var value = Read(result, "result") ?? Format(result);
            request = expression ?? request;
            summary = call.Status == ToolInvocationStatus.Succeeded ? Join(expression, value, " → ") : expression;
            response = value;
        }
        else if (isChat)
        {
            var target = Read(args, "title") ?? Read(args, "name");
            var status = Read(result, "status");
            var message = Read(result, "result") ?? Read(result, "message") ?? Read(result, "error");
            summary = name switch
            {
                "create_chat" => target,
                "send_message" => Read(args, "message"),
                "wait_for_response" or "get_chat_result" => message ?? status,
                _ => status
            };
            request = name switch
            {
                "create_chat" => target ?? "New chat",
                "send_message" => Read(args, "message") ?? "Send to chat",
                "wait_for_response" => "Wait for the requested run",
                _ => title
            };
            response = message ?? status ?? (result is { ValueKind: JsonValueKind.Array } array
                ? $"{array.GetArrayLength()} results"
                : name == "create_chat" ? "Chat created" : name == "close_chat" ? "Chat closed" : Format(result, hideIdentifiers: true));
        }
        else
        {
            response = Format(result) ?? call.Result;
        }

        return new(title, Abbreviate(summary, 94), request, response, isChat);
    }

    public static TimeSpan? GetDuration(ToolInvocationViewState call) =>
        call.CompletedAt is { } end && call.StartedAt > DateTimeOffset.UnixEpoch && end >= call.StartedAt
            ? end - call.StartedAt
            : null;

    public static Guid? GetRelatedChatId(ToolInvocationViewState call)
    {
        if (!IsChatManagement(call))
            return null;
        var id = Read(ExtractPayload(Parse(call.Result)), "chatId") ?? Read(Parse(call.Arguments), "chatId");
        return Guid.TryParse(id, out var chatId) ? chatId : null;
    }

    public static bool IsChatManagement(ToolInvocationViewState call) =>
        call.ServerName.Contains("Chat Management", StringComparison.OrdinalIgnoreCase);

    private static string FriendlyToolName(string name)
    {
        // Older saved traces sometimes retained the generated eight-hex binding prefix.
        var dot = name.IndexOf('.');
        return dot == 8 && name[..dot].All(Uri.IsHexDigit) ? name[(dot + 1)..] : name;
    }

    private static string Humanize(string name)
    {
        var value = name.Replace('_', ' ').Replace('-', ' ').Trim();
        return value.Length == 0 ? "Tool" : char.ToUpperInvariant(value[0]) + value[1..];
    }

    private static string? Join(string? first, string? second, string separator) =>
        first is null ? second : second is null ? first : first + separator + second;

    private static string? Abbreviate(string? text, int limit) =>
        text is null ? null : text.Length <= limit ? text : text[..limit] + "…";

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(json);
        }
    }

    private static JsonElement? ExtractPayload(JsonElement? element)
    {
        if (Property(element, "structuredContent") is { ValueKind: not JsonValueKind.Null } structured)
            return structured;
        if (Property(element, "content") is { ValueKind: JsonValueKind.Array } blocks)
        {
            var texts = blocks.EnumerateArray().Select(block => Read(block, "text"))
                .Where(static text => text is not null).ToArray();
            if (texts.Length == 1)
                return Parse(texts[0]);
            if (texts.Length > 1)
                return JsonSerializer.SerializeToElement(string.Join("\n", texts));
            // Non-text MCP content remains available in the original diagnostic payload.
            return JsonSerializer.SerializeToElement($"{blocks.GetArrayLength()} content item(s)");
        }
        return element;
    }

    private static JsonElement? Property(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(name, out var value) ? value : null;

    private static string? Read(JsonElement? element, string name) => Format(Property(element, name));

    private static string? Format(JsonElement? element, bool hideIdentifiers = false)
    {
        if (element is null || element.Value.ValueKind == JsonValueKind.Null)
            return null;
        if (element.Value.ValueKind == JsonValueKind.String)
            return element.Value.GetString();
        if (hideIdentifiers && element.Value.ValueKind == JsonValueKind.Object)
        {
            var fields = element.Value.EnumerateObject()
                .Where(static p => !p.Name.EndsWith("Id", StringComparison.OrdinalIgnoreCase) && p.Name != "_meta")
                .ToDictionary(static p => p.Name, static p => p.Value);
            return ReadableJson.Format(fields);
        }
        return ReadableJson.Format(element.Value);
    }
}
