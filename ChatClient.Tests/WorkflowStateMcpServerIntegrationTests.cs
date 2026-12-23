using ChatClient.Api.Services.BuiltIn;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Services.WorkflowState;
using ModelContextProtocol.Client;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class WorkflowStateMcpServerIntegrationTests
{
    [Fact]
    public void WorkflowStateServer_KeepsExistingMcpIdentity()
    {
        var descriptor = BuiltInWorkflowStateMcpServerTools.Descriptor;
        Assert.Equal(Guid.Parse("c6f1b7d3-f90b-4dc7-b416-4435af0c1b82"), descriptor.Id);
        Assert.Equal("built-in-workflow-state", descriptor.Key);
        Assert.Equal("Built-in Workflow State MCP Server", descriptor.Name);
    }

    [Fact]
    public async Task WorkflowStateServer_ExposesExpectedTools_AndRoundTripsState()
    {
        await using var fixture = new WorkflowStateMcpFixture();
        var sessionId = await fixture.InitializeWorkflowRunAsync();
        var client = await fixture.CreateClientAsync(sessionId);
        var tools = (await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).ToList();

        Assert.DoesNotContain(tools, static tool => string.Equals(tool.Name, "session_get_context", StringComparison.Ordinal));
        Assert.DoesNotContain(tools, static tool => string.Equals(tool.Name, "session_create", StringComparison.Ordinal));
        Assert.Contains(tools, static tool => string.Equals(tool.Name, "session_get", StringComparison.Ordinal));
        Assert.Contains(tools, static tool => string.Equals(tool.Name, "session_set_phase", StringComparison.Ordinal));
        Assert.DoesNotContain(tools, static tool => string.Equals(tool.Name, "session_attach_document", StringComparison.Ordinal));
        Assert.Contains(tools, static tool => string.Equals(tool.Name, "session_get_document", StringComparison.Ordinal));
        Assert.DoesNotContain(tools, static tool => string.Equals(tool.Name, "session_set_parameter", StringComparison.Ordinal));
        Assert.Contains(tools, static tool => string.Equals(tool.Name, "session_get_parameter", StringComparison.Ordinal));
        Assert.DoesNotContain(tools, static tool => string.Equals(tool.Name, "session_append_turn", StringComparison.Ordinal));
        Assert.DoesNotContain(tools, static tool => string.Equals(tool.Name, "session_list_turns", StringComparison.Ordinal));
        Assert.Contains(tools, static tool => string.Equals(tool.Name, "session_save_summary", StringComparison.Ordinal));

        var toolMap = tools.ToDictionary(static tool => tool.Name, StringComparer.OrdinalIgnoreCase);

        var phaseUpdated = GetStructuredContent(await CallToolAsync(
            toolMap["session_set_phase"],
            new Dictionary<string, object?>
            {
                ["sessionId"] = sessionId,
                ["phase"] = "behavioural"
            }));
        Assert.Equal("behavioural", GetProperty(phaseUpdated, "phase").GetString());

        var document = GetStructuredContent(await CallToolAsync(
            toolMap["session_get_document"],
            new Dictionary<string, object?>
            {
                ["sessionId"] = sessionId,
                ["kind"] = "resume"
            }));
        Assert.Contains("Backend engineer", GetProperty(document, "markdown").GetString(), StringComparison.Ordinal);

        var loadedParameter = GetStructuredContent(await CallToolAsync(
            toolMap["session_get_parameter"],
            new Dictionary<string, object?>
            {
                ["sessionId"] = sessionId,
                ["key"] = "response_language"
            }));
        Assert.Equal("English", GetProperty(loadedParameter, "value").GetString());

        var summary = GetStructuredContent(await CallToolAsync(
            toolMap["session_save_summary"],
            new Dictionary<string, object?>
            {
                ["sessionId"] = sessionId,
                ["label"] = "final",
                ["markdown"] = "Strong behavioural answers."
            }));
        Assert.Equal("final", GetProperty(summary, "label").GetString());

        var snapshot = GetStructuredContent(await CallToolAsync(
            toolMap["session_get"],
            new Dictionary<string, object?>
            {
                ["sessionId"] = sessionId
            }));
        Assert.Equal("behavioural", GetProperty(snapshot, "phase").GetString());
        Assert.False(snapshot.TryGetProperty("turnCount", out _));
        Assert.Single(GetProperty(snapshot, "documents").EnumerateArray());
        Assert.Single(GetProperty(snapshot, "parameters").EnumerateArray());
        Assert.Single(GetProperty(snapshot, "summaries").EnumerateArray());
    }

    [Fact]
    public async Task WorkflowStateServer_UsesBoundSessionId_WhenToolArgumentIsOmitted()
    {
        await using var fixture = new WorkflowStateMcpFixture();
        var sessionId = await fixture.InitializeWorkflowRunAsync();

        var boundClient = await fixture.CreateClientAsync(sessionId);
        var toolMap = (await boundClient.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken))
            .ToDictionary(static tool => tool.Name, StringComparer.OrdinalIgnoreCase);

        var phaseUpdated = GetStructuredContent(await CallToolAsync(
            toolMap["session_set_phase"],
            new Dictionary<string, object?>
            {
                ["phase"] = "technical"
            }));
        Assert.Equal("technical", GetProperty(phaseUpdated, "phase").GetString());

        var snapshot = GetStructuredContent(await CallToolAsync(toolMap["session_get"], []));
        Assert.Equal(sessionId, GetProperty(snapshot, "sessionId").GetString());
        Assert.Equal("technical", GetProperty(snapshot, "phase").GetString());
        Assert.Single(GetProperty(snapshot, "documents").EnumerateArray());
        Assert.Single(GetProperty(snapshot, "parameters").EnumerateArray());
    }

    private static async Task<JsonElement> CallToolAsync(McpClientTool tool, Dictionary<string, object?> arguments)
    {
        var result = await tool.CallAsync(arguments, null, null);
        return JsonSerializer.SerializeToElement(result);
    }

    private static JsonElement GetStructuredContent(JsonElement toolResult)
    {
        if (TryGetProperty(toolResult, "structuredContent", out var structuredContent))
        {
            return TryGetProperty(structuredContent, "result", out var payload)
                ? payload
                : structuredContent;
        }

        throw new Xunit.Sdk.XunitException($"Tool result does not contain structuredContent: {toolResult}");
    }

    private static JsonElement GetProperty(JsonElement element, string propertyName)
    {
        if (TryGetProperty(element, propertyName, out var value))
        {
            return value;
        }

        throw new Xunit.Sdk.XunitException($"Property '{propertyName}' was not found in {element}");
    }

    private static bool TryGetProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private sealed class WorkflowStateMcpFixture : IAsyncDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "workflow-state-mcp", Guid.NewGuid().ToString("N")));
        private readonly BuiltInMcpTestHost _host = new();

        public string DatabaseFilePath => Path.Combine(_root.FullName, "workflow-state.db");

        public async Task<string> InitializeWorkflowRunAsync()
        {
            var sessionId = Guid.NewGuid().ToString("N");
            var repository = new SqliteWorkflowStateRepository();
            await repository.CreateSessionAsync(
                DatabaseFilePath,
                sessionId,
                "Interview Prep",
                "Prepare for backend interview.",
                TestContext.Current.CancellationToken);
            await repository.UpsertDocumentAsync(
                DatabaseFilePath,
                sessionId,
                "resume",
                "# Resume\nBackend engineer.",
                "Resume",
                "resume.md",
                TestContext.Current.CancellationToken);
            await repository.UpsertParameterAsync(
                DatabaseFilePath,
                sessionId,
                "response_language",
                "text",
                "English",
                TestContext.Current.CancellationToken);
            return sessionId;
        }

        public async Task<McpClient> CreateClientAsync(string? sessionId = null)
        {
            var binding = new McpServerSessionBinding
            {
                ServerId = BuiltInWorkflowStateMcpServerTools.Descriptor.Id,
                Parameters = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    [WorkflowStateStore.DatabaseFileParameter] = DatabaseFilePath,
                    [WorkflowStateStore.SessionIdParameter] = sessionId
                }
            };

            return await _host.ConnectAsync(binding);
        }

        public async ValueTask DisposeAsync()
        {
            await _host.DisposeAsync();

            try
            {
                if (_root.Exists)
                {
                    _root.Delete(recursive: true);
                }
            }
            catch
            {
            }
        }
    }
}
