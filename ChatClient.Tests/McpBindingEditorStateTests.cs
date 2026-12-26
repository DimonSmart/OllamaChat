using System.Text.Json;
using ChatClient.Api.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Tests;

public sealed class McpBindingEditorStateTests
{
    private sealed class Catalog : IAppToolCatalog
    {
        public int Calls { get; private set; }
        public List<McpClientRequestContext> Requests { get; } = [];
        public Func<McpClientRequestContext, Task<IReadOnlyList<AppToolDescriptor>>> Discover { get; set; }
            = context => Task.FromResult<IReadOnlyList<AppToolDescriptor>>(Tools(context, 50));

        public Task<IReadOnlyList<AppToolDescriptor>> ListToolsAsync(
            McpClientRequestContext? requestContext = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Requests.Add(requestContext!);
            return Discover(requestContext!);
        }
    }

    private static AppToolDescriptor[] Tools(McpClientRequestContext context, int count) =>
        Enumerable.Range(1, count).Select(i => new AppToolDescriptor(
            $"binding:{context.Bindings[0].BindingId:N}:tool-{i}", context.Bindings[0].ServerName!,
            $"tool-{i}", $"Tool {i}", $"Description {i}", default, null, false, false, false, false, false,
            (_, _) => Task.FromResult<object>(new object()), BindingId: context.Bindings[0].BindingId)).ToArray();

    private static McpServerConfig Server(string name = "Test server") => new()
    {
        Id = Guid.NewGuid(),
        Name = name
    };

    private static (McpBindingEditorState State, Catalog Catalog, List<McpServerSessionBinding> Bindings,
        McpBindingEditorState.Row Row) Setup(McpServerConfig? server = null)
    {
        var catalog = new Catalog();
        var state = new McpBindingEditorState(catalog);
        List<McpServerSessionBinding> bindings = [];
        state.Synchronize(bindings, [server ?? Server()]);
        return (state, catalog, bindings, Assert.Single(state.Rows));
    }

    [Fact]
    public async Task ServerTransitions_PreserveMetadata_AndExplicitListsNeverGrantFutureTools()
    {
        var (state, catalog, bindings, row) = Setup();
        Assert.False(McpBindingEditorState.IsActive(row.Binding));
        Assert.Empty(bindings);
        state.SetServerEnabled(row, true);
        Assert.True(McpBindingEditorState.IsActive(row.Binding));
        Assert.True(row.Binding.SelectAllTools);
        Assert.Single(bindings);
        row.Binding.Parameters["file"] = "document.md";
        row.Binding.Roots.Add("/root");
        row.Binding.DisplayName = "Document";

        await state.DiscoverAsync(row);
        state.ToggleTool(row, "tool-1", false);
        Assert.True(McpBindingEditorState.IsActive(row.Binding));
        Assert.Equal(49, row.Binding.SelectedTools.Count);
        state.ToggleTool(row, "tool-1", true);
        Assert.Equal(50, row.Binding.SelectedTools.Count);
        Assert.False(row.Binding.SelectAllTools);
        state.SetServerEnabled(row, false);
        Assert.False(McpBindingEditorState.IsActive(row.Binding));
        Assert.Equal(50, row.Binding.SelectedTools.Count);
        state.SetServerEnabled(row, true);
        Assert.True(McpBindingEditorState.IsActive(row.Binding));
        Assert.False(row.Binding.SelectAllTools);
        Assert.Equal(50, row.Binding.SelectedTools.Count);
        state.AllowAllTools(row);
        Assert.True(row.Binding.SelectAllTools);
        Assert.Empty(row.Binding.SelectedTools);
        state.SetServerEnabled(row, false);
        Assert.False(McpBindingEditorState.IsActive(row.Binding));
        Assert.Equal("document.md", row.Binding.Parameters["file"]);
        Assert.Equal("/root", Assert.Single(row.Binding.Roots));
        Assert.Equal("Document", row.Binding.DisplayName);
        Assert.Equal(1, catalog.Calls);
    }

    [Fact]
    public async Task SelectingOneToolOnOffServer_AndDeselectingLastTool()
    {
        var (state, catalog, bindings, row) = Setup();
        await state.DiscoverAsync(row);
        Assert.Empty(bindings);
        Assert.False(row.Binding.Enabled);
        Assert.True(Assert.Single(catalog.Requests).Bindings[0].Enabled);
        state.ToggleTool(row, "tool-2", true);
        Assert.True(row.Binding.Enabled);
        Assert.False(row.Binding.SelectAllTools);
        Assert.Equal("tool-2", Assert.Single(row.Binding.SelectedTools));
        state.ToggleTool(row, "tool-2", false);
        Assert.False(row.Binding.Enabled);
        Assert.Empty(row.Binding.SelectedTools);
        Assert.Same(row.Binding, Assert.Single(bindings));
    }

    [Fact]
    public async Task TwentyServersAndFiftyTools_BrowsingDoesNotEditConfiguration()
    {
        var catalog = new Catalog();
        var state = new McpBindingEditorState(catalog);
        List<McpServerSessionBinding> bindings = [];
        state.Synchronize(bindings, Enumerable.Range(1, 20).Select(i => Server($"Server {i}")).ToArray());
        Assert.Equal(20, state.Rows.Count);
        Assert.Equal(0, catalog.Calls);
        var row = state.Rows[0];
        row.Expanded = true;
        await state.DiscoverAsync(row);
        Assert.Equal(50, row.Tools!.Count);
        Assert.Equal(1, catalog.Calls);
        Assert.True(McpBindingEditorState.IsVisible(row, "Description 50", false));
        Assert.True(McpBindingEditorState.IsVisible(row, "tool-50", false));
        Assert.False(McpBindingEditorState.IsVisible(row, "tool-50", true));
        Assert.False(McpBindingEditorState.IsVisible(state.Rows[1], "tool-50", false));
        row.Expanded = false;
        row.Expanded = true;
        await state.DiscoverAsync(row);
        Assert.Equal(1, catalog.Calls);
        Assert.Empty(bindings);
    }

    [Fact]
    public void MultipleBindings_RoundTripIndependentConfiguration()
    {
        var server = Server();
        var (state, catalog, bindings, first) = Setup(server);
        state.SetServerEnabled(first, true);
        first.Binding.DisplayName = "First";
        first.Binding.Parameters["document"] = "one.md";
        var second = state.AddBinding(first);
        second.Binding.DisplayName = "Second";
        second.Binding.Parameters["document"] = "two.md";
        state.ToggleTool(second, "read", true);
        Assert.NotEqual(first.Binding.BindingId, second.Binding.BindingId);
        Assert.True(first.Binding.SelectAllTools);
        Assert.False(second.Binding.SelectAllTools);
        var saved = JsonSerializer.Deserialize<List<McpServerSessionBinding>>(JsonSerializer.Serialize(bindings))!;
        var reopened = new McpBindingEditorState(catalog);
        reopened.Synchronize(saved, [server]);
        Assert.Equal(2, reopened.Rows.Count);
        Assert.Equal("one.md", reopened.Rows.Single(row => row.Name == "First").Binding.Parameters["document"]);
        Assert.Equal("read", Assert.Single(reopened.Rows.Single(row => row.Name == "Second").Binding.SelectedTools));
        reopened.Remove(reopened.Rows[0]);
        Assert.Single(saved);
        Assert.Single(reopened.Rows);
    }

    [Fact]
    public async Task RequiredParameters_PreventDiscoveryUntilProvided()
    {
        var server = Server();
        server.OverrideDefinitions.Add(new McpOverrideDefinition { Key = "count", Kind = "int", Required = true });
        var (state, catalog, bindings, row) = Setup(server);
        state.SetServerEnabled(row, true);
        Assert.NotNull(McpBindingEditorState.ConfigurationError(row));
        await state.DiscoverAsync(row);
        Assert.Equal(0, catalog.Calls);
        row.Binding.Parameters["count"] = "invalid";
        Assert.NotNull(McpBindingEditorState.ConfigurationError(row));
        row.Binding.Parameters["count"] = "12";
        Assert.Null(McpBindingEditorState.ConfigurationError(row));
        await state.DiscoverAsync(row);
        Assert.Equal(1, catalog.Calls);
    }

    [Fact]
    public async Task FailureAndRetry_DoNotPruneUnknownToolsOrChangeEnabled()
    {
        var (state, catalog, bindings, row) = Setup();
        state.ToggleTool(row, "previous-tool", true);
        catalog.Discover = _ => throw new InvalidOperationException("secret transport error");
        await state.DiscoverAsync(row);
        Assert.NotNull(row.Error);
        Assert.DoesNotContain("secret", row.Error!);
        Assert.Equal("previous-tool", Assert.Single(row.Binding.SelectedTools));
        Assert.True(row.Binding.Enabled);
        catalog.Discover = context => Task.FromResult<IReadOnlyList<AppToolDescriptor>>(Tools(context, 50));
        await state.DiscoverAsync(row, retry: true);
        Assert.Null(row.Error);
        Assert.Equal(50, row.Tools!.Count);
        Assert.Equal("previous-tool", Assert.Single(row.Binding.SelectedTools));
        Assert.False(row.Binding.SelectAllTools);
        Assert.Equal(2, catalog.Calls);
        Assert.Equal("previous-tool", Assert.Single(McpBindingEditorState.GetUnavailableSelectedTools(row)));
        Assert.True(McpBindingEditorState.IsVisible(row, "previous-tool", true));
        state.ToggleTool(row, "previous-tool", false);
        Assert.False(row.Binding.Enabled);
    }

    [Fact]
    public async Task InvalidationDuringDiscovery_IgnoresStaleResults()
    {
        var (state, catalog, bindings, row) = Setup();
        var stale = new TaskCompletionSource<IReadOnlyList<AppToolDescriptor>>(TaskCreationOptions.RunContinuationsAsynchronously);
        catalog.Discover = _ => stale.Task;
        var old = state.DiscoverAsync(row);
        Assert.True(row.Loading);
        row.Binding.Parameters["file"] = "new.md";
        state.Invalidate(row);
        catalog.Discover = context => Task.FromResult<IReadOnlyList<AppToolDescriptor>>(Tools(context, 2));
        await state.DiscoverAsync(row);
        stale.SetResult(Tools(catalog.Requests[0], 50));
        await old;
        Assert.False(row.Loading);
        Assert.Equal(2, row.Tools!.Count);
        Assert.Null(row.Error);
        Assert.Empty(bindings);
        Assert.Equal("new.md", catalog.Requests[1].Bindings[0].Parameters["file"]);
    }

    [Fact]
    public async Task LegacyIdentity_IsNotMutatedByDiscovery()
    {
        var server = Server();
        var binding = new McpServerSessionBinding
        {
            ServerName = server.Name,
            Enabled = false,
            SelectAllTools = false,
            SelectedTools = ["old"]
        };
        var original = JsonSerializer.Serialize(binding);
        var catalog = new Catalog();
        var state = new McpBindingEditorState(catalog);
        state.Synchronize([binding], [server]);
        await state.DiscoverAsync(Assert.Single(state.Rows));
        Assert.Equal(original, JsonSerializer.Serialize(binding));
    }
}
