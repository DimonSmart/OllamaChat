using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Client.ViewModels;
using ChatClient.Api.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Domain.Models;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;
using System.ClientModel.Primitives;

namespace ChatClient.Tests;

public sealed class ProviderReasoningChatClientTests
{
    [Fact]
    public void SdkRoundTripPreservesCompatibleReasoningField()
    {
        var raw = ModelReaderWriter.Read<StreamingChatCompletionUpdate>(BinaryData.FromString(
            """{"id":"demo","object":"chat.completion.chunk","created":1,"model":"demo","choices":[{"index":0,"delta":{"role":"assistant","reasoning_content":"provider thought"},"finish_reason":null}]}"""),
            ModelReaderWriterOptions.Json)!;
        Assert.Equal("provider thought", ProviderReasoningChatClient.ExtractReasoning(raw, "delta"));
    }

    [Fact]
    public void ReasoningProjectionRemainsSeparateFromAnswer()
    {
        var projection = new HarnessResponseEventProjector(NullLogger<HarnessResponseEventProjector>.Instance).CreateProjection();
        var events = projection.Project(new AgentResponseUpdate(Microsoft.Extensions.AI.ChatRole.Assistant,
            [new TextReasoningContent("one "), new TextReasoningContent("two"), new TextContent("answer")]),
            new Dictionary<string, AgenticRegisteredTool>());
        var stream = new StreamingAppChatMessage("", DateTime.Now, AppChatRole.Assistant);
        foreach (var responseEvent in events)
            if (responseEvent is HarnessReasoningDelta reasoning)
                stream.AppendReasoning(reasoning.Text);
            else if (responseEvent is HarnessTextDelta text)
                stream.Append(text.Text);
        var view = AppChatMessageViewModel.CreateFromDomainModel(stream);
        Assert.Equal("answer", view.Content);
        Assert.Equal("one two", Assert.Single(view.ThinkSegments));
        stream.ReplaceAnswer("final");
        Assert.Equal("final", AppChatMessageViewModel.CreateFromDomainModel(stream).Content);
    }
}
