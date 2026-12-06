using ChatClient.Api.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class McpSessionBindingTransportTests
{
    [Fact]
    public void StandardServerReceivesOnlyConfiguredArguments()
    {
        var binding = new McpServerSessionBinding { ServerName = "External", SelectedTools = ["kb_read"], SelectAllTools = false };
        Assert.Equal(["--project-root", "/project"], McpSessionBindingTransport.AppendArguments(
            ["--project-root", "/project"], binding, passSessionBindingArgument: false));
    }

    [Fact]
    public void LegacyServerStillReceivesBindingArgument()
    {
        var binding = new McpServerSessionBinding { ServerName = "Legacy", Roots = ["/project"] };
        var args = McpSessionBindingTransport.AppendArguments(["--test"], binding);
        Assert.Equal(["--test", McpSessionBindingTransport.ArgumentName, McpSessionBindingTransport.Serialize(binding)], args);
    }

    [Fact]
    public void StandardServerCannotSilentlyDiscardScopeRestrictions()
    {
        var binding = new McpServerSessionBinding { ServerName = "External", Roots = ["/project"] };
        Assert.Throws<InvalidOperationException>(() =>
            McpSessionBindingTransport.AppendArguments([], binding, passSessionBindingArgument: false));
        binding.Roots.Clear();
        binding.Parameters["path"] = "/project/note.md";
        Assert.Throws<InvalidOperationException>(() =>
            McpSessionBindingTransport.AppendArguments([], binding, passSessionBindingArgument: false));
    }
}
