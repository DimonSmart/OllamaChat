using ChatClient.Api.Client.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class AgentHierarchyTests
{
    [Theory]
    [InlineData("  Programming / C#  ", "Programming/C#")]
    [InlineData("Default Assistant", "Default Assistant")]
    [InlineData("A / B / C / D", "A/B/C/D")]
    public void NormalizesSegments(string input, string expected) =>
        Assert.Equal(expected, AgentNameRules.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("/A")]
    [InlineData("A/")]
    [InlineData("A//B")]
    [InlineData("A/ /B")]
    public void RejectsEmptySegments(string input) =>
        Assert.Throws<ArgumentException>(() => AgentNameRules.Normalize(input));

    [Fact]
    public void BuildsSortedTreeAndFiltersByNameOrDescription()
    {
        var agents = new[]
        {
            new AgentTemplateDefinition { AgentName = "Demos/Factory/Worker", Summary = "Implementation" },
            new AgentTemplateDefinition { AgentName = "Default Assistant" },
            new AgentTemplateDefinition { AgentName = "Demos/Factory/Deep/Reviewer", Summary = "Review" },
            new AgentTemplateDefinition { AgentName = "Programming/C#" }
        };
        var rows = AgentHierarchy.Build(agents, a => a.AgentName, a => a.Summary);
        Assert.Equal(new[] { "Default Assistant", "Demos", "Factory", "Deep", "Reviewer", "Worker", "Programming", "C#" },
            rows.Select(r => r.Label));
        Assert.Equal(new[] { "Demos", "Demos/Factory", "Demos/Factory/Deep" }, rows[4].Ancestors);
        Assert.Equal(2, rows[1].Count);
        Assert.Same(agents[2], rows[4].Item);
        var filtered = AgentHierarchy.Build(agents, a => a.AgentName, a => a.Summary, "IMPLEMENTATION");
        Assert.Equal(new[] { "Demos", "Factory", "Worker" }, filtered.Select(r => r.Label));
        Assert.Equal(3, AgentHierarchy.Build(agents, a => a.AgentName, a => a.Summary, "factory/worker").Count);
        agents[0].AgentName = "Other/Worker";
        Assert.Contains(AgentHierarchy.Build(agents, a => a.AgentName, a => a.Summary), r => r.IsGroup && r.FullName == "Other");
    }
}
