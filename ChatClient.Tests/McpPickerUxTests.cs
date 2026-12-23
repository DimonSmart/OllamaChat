using ChatClient.Api.Services;
using ChatClient.Api.Services.BuiltIn;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class McpPickerUxTests
{
    [Fact]
    public void BuiltInPickerNameIsShortButExternalNamesAreNotChanged()
    {
        var builtIn = BuiltInMathServerTools.Descriptor;
        var external = new McpServerConfig { Name = "Built-in Math MCP Server" };
        Assert.Equal("Math", McpBindingPresentation.ShortPickerServerName(builtIn));
        Assert.Equal("Built-in Math MCP Server", McpBindingPresentation.ShortPickerServerName(external));
        Assert.Equal("Built-in Math MCP Server", builtIn.Name);
    }

    [Theory]
    [InlineData(false, true, 0, "Choose tools", "disabled")]
    [InlineData(true, true, 0, "All tools", "future tools are enabled")]
    [InlineData(true, false, 1, "1 selected", "will not be enabled")]
    [InlineData(true, false, 3, "3 selected", "will not be enabled")]
    public void ScopeDistinguishesAllFutureToolsFromExplicitSelection(bool enabled,
        bool all, int selected, string label, string description)
    {
        var binding = new McpServerSessionBinding
        {
            ServerName = "Test",
            Enabled = enabled,
            SelectAllTools = all,
            SelectedTools = Enumerable.Range(1, selected).Select(i => $"tool-{i}").ToList()
        };

        Assert.Equal(label, McpBindingPresentation.PickerToolScope(binding));
        Assert.Contains(description, McpBindingPresentation.PickerToolScopeDescription(binding), StringComparison.OrdinalIgnoreCase);
    }
}
