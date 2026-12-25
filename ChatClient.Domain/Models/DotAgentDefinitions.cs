namespace ChatClient.Domain.Models;

/// <summary>The shipped Dot coordinator and its reusable topic-agent definition.</summary>
public static class DotAgentDefinitions
{
    public static readonly Guid DotId = Guid.Parse("6df70f81-8b09-44c8-8ee8-dca525353c11");
    public static readonly Guid TopicId = Guid.Parse("6df70f81-8b09-44c8-8ee8-dca525353c12");

    public static bool IsDot(string? id) => Guid.TryParse(id, out var value) && value == DotId;
    public static bool IsTopic(string? id) => Guid.TryParse(id, out var value) && value == TopicId;
}
