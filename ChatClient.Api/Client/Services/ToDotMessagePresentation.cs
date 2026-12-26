using ChatClient.Domain.Models;
using ChatClient.Api.Services.ToDot;

namespace ChatClient.Api.Client.Services;

/// <summary>Project a host-generated ToDot delivery for display only. Never change the saved or model-facing message.</summary>
internal sealed record ToDotMessagePresentation(string VisibleText, string RawText, ToDotDeliveryKind Kind)
{
    internal static ToDotMessagePresentation? Project(IAppChatMessage message) =>
        message.ToDotDelivery is { } delivery
            ? new(delivery.Kind == ToDotDeliveryKind.Failed ? "Failed: " + message.Content : message.Content,
                ToDotDeliveryText.ModelText(delivery, message.Content), delivery.Kind)
            : Parse(message.Role, message.AgentId, message.Content);

    // Saved chats from before typed deliveries retain their original presentation.
    internal static ToDotMessagePresentation? Parse(AppChatRole role, string? agentId, string text)
    {
        if (role != AppChatRole.User || agentId?.StartsWith("chat:", StringComparison.OrdinalIgnoreCase) != true ||
            !Guid.TryParse(agentId[5..], out _))
            return null;

        var normalized = text.ReplaceLineEndings("\n");
        var brand = normalized.StartsWith("[ToDot task ", StringComparison.Ordinal) ? "ToDot" :
            normalized.StartsWith("[Dot task ", StringComparison.Ordinal) ? "Dot" : null;
        if (brand is null)
            return null;
        var requestPrefix = $"[{brand} task ";
        var resultPrefix = $"[{brand} task result ";
        const string topicSeparator = "] Topic: ";
        const string requestSeparator = "\nDelegated request: ";
        var result = normalized.StartsWith(resultPrefix, StringComparison.Ordinal);
        var prefix = result ? resultPrefix : requestPrefix;
        if (!normalized.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var topic = normalized.IndexOf(topicSeparator, prefix.Length, StringComparison.Ordinal);
        if (topic < 0 || !Guid.TryParseExact(normalized[prefix.Length..topic], "D", out _))
            return null;
        var request = normalized.IndexOf(requestSeparator, topic + topicSeparator.Length, StringComparison.Ordinal);
        if (request < 0)
            return null;
        var start = request + requestSeparator.Length;
        string visible;
        var kind = ToDotDeliveryKind.Request;
        if (result)
        {
            const string answer = "\nResult:\n";
            const string failed = "\nFailed: ";
            var answerIndex = normalized.IndexOf(answer, start, StringComparison.Ordinal);
            var failureIndex = normalized.IndexOf(failed, start, StringComparison.Ordinal);
            if (answerIndex >= 0 && (failureIndex < 0 || answerIndex < failureIndex))
            {
                visible = normalized[(answerIndex + answer.Length)..];
                kind = ToDotDeliveryKind.Result;
            }
            else if (failureIndex >= 0)
            {
                visible = "Failed: " + normalized[(failureIndex + failed.Length)..];
                kind = ToDotDeliveryKind.Failed;
            }
            else
                return null;
        }
        else
        {
            const string original = "\nOriginal user message (use only the part relevant to this topic):\n";
            var end = normalized.IndexOf(original, start, StringComparison.Ordinal);
            visible = end < 0 ? normalized[start..] : normalized[start..end];
        }

        return string.IsNullOrWhiteSpace(visible) ? null : new(visible, text, kind);
    }
}
