using ChatClient.Api.Client.Markdown;
using ChatClient.Api.Client.Services;
using ChatClient.Domain.Models;
using DimonSmart.AiUtils;
using System.Collections.Generic;
using System.Linq;

namespace ChatClient.Api.Client.ViewModels;

public class AppChatMessageViewModel
{
    public Guid Id { get; set; }
    public string RawContent { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string HtmlContent { get; set; } = string.Empty;
    private ToDotMessagePresentation? toDotPresentation;
    public string DisplayContent => toDotPresentation?.VisibleText ?? Content;
    public string DisplayHtmlContent => toDotPresentation is null ? HtmlContent : AppMarkdown.ToHtmlModelOutput(toDotPresentation.VisibleText);
    public string? ToDotRoutingRawText => toDotPresentation?.RawText;
    // Host results enter the model as User input, but they are answers from another agent in the transcript.
    public bool IsAssistantPresentation => Role == AppChatRole.Assistant ||
        toDotPresentation?.Kind is ToDotDeliveryKind.Result or ToDotDeliveryKind.Failed;
    public IReadOnlyCollection<string> ThinkSegments { get; set; } = [];
    public IReadOnlyCollection<string> HtmlThinkSegments { get; set; } = [];
    public IReadOnlyCollection<ToolInvocationViewState> ToolInvocations { get; set; } = [];
    public IReadOnlyCollection<RagRetrievalTrace> RagRetrievals { get; set; } = [];
    public DateTime MsgDateTime { get; set; }
    public AppChatRole Role { get; set; }
    public string? Statistics { get; set; }
    public ChatRunUsage? Usage { get; set; }
    public bool IsStreaming { get; set; }
    public bool IsCanceled { get; set; }
    public SteeringMessageMetadata? Steering { get; set; }
    public ChatContextMarkEvent? ContextMarkEvent { get; set; }
    public IReadOnlyList<AppChatMessageFile> Files { get; set; } = [];
    public string? AgentId { get; set; }
    public string? AgentName { get; set; }

    public AppChatMessageViewModel UpdateFromDomainModel(IAppChatMessage message)
    {
        Id = message.Id;
        toDotPresentation = ToDotMessagePresentation.Project(message);
        RawContent = toDotPresentation?.RawText ?? message.Content;
        MsgDateTime = message.MsgDateTime;
        Role = message.Role;
        AgentId = message.AgentId;
        AgentName = message.AgentName;
        Statistics = message.Statistics;
        Usage = message.Usage;
        IsStreaming = message.IsStreaming;
        IsCanceled = message.IsCanceled;
        Steering = message.Steering?.Clone();
        ContextMarkEvent = message.ContextMarkEvent;
        Files = message.Files;
        ToolInvocations = message.ToolInvocations;
        RagRetrievals = message.RagRetrievals;
        var result = ThinkTagParser.ExtractThinkAnswer(message.Content);

        ThinkSegments = result.ThoughtSegments;
        HtmlThinkSegments = result.ThoughtSegments
            .Select(AppMarkdown.ToHtmlModelOutput)
            .ToList()
            .AsReadOnly();
        Content = result.Answer;
        HtmlContent = AppMarkdown.ToHtmlModelOutput(result.Answer);

        return this;
    }

    public static AppChatMessageViewModel CreateFromDomainModel(IAppChatMessage message) => new AppChatMessageViewModel().UpdateFromDomainModel(message);
}
