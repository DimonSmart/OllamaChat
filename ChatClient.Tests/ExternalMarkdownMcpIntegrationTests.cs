using ChatClient.Api.Services;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Moq;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class ExternalMarkdownMcpIntegrationTests
{
    public static bool IsConfigured => !string.IsNullOrWhiteSpace(
        Environment.GetEnvironmentVariable("OLLAMACHAT_TEST_LOCAL_VECTOR_SEARCH_MCP"));

    [Fact(Skip = "Set OLLAMACHAT_TEST_LOCAL_VECTOR_SEARCH_MCP to the external MCP executable.", SkipUnless = nameof(IsConfigured))]
    public async Task StandardExternalServerSupportsMarkdownNavigationSearchAndEdit()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("ollamachat-markdown-mcp-").FullName;
        try
        {
            var source = Path.Combine(root, "sample.md");
            var yaml = Path.Combine(root, "test-config.yml");
            await File.WriteAllTextAsync(source, "# First\n\nOrchardtoken original paragraph.\n\n# Second\n\nKeep this paragraph.\n", token);
            await File.WriteAllTextAsync(yaml, "knowledgeBase:\n  allowWrites: true\n", token);
            var server = new McpServerConfig
            {
                Id = Guid.NewGuid(),
                Name = "External Markdown",
                Command = Environment.GetEnvironmentVariable("OLLAMACHAT_TEST_LOCAL_VECTOR_SEARCH_MCP"),
                Arguments = ["--project-root", root, "--config", yaml, "--embedding-provider", "none", "--search-mode", "lexical"],
                PassSessionBindingArgument = false
            };
            var config = new Mock<IMcpServerConfigService>();
            config.Setup(service => service.GetAllAsync()).ReturnsAsync([server]);
            await using var application = BuiltInMcpTestHost.CreateServices(services => services.AddSingleton(config.Object));
            await using var session = application.CreateAsyncScope();
            var clients = session.ServiceProvider.GetRequiredService<IMcpClientService>();
            var handle = Assert.Single(await clients.GetMcpClientsAsync(new McpClientRequestContext([
                new McpServerSessionBinding { ServerId = server.Id, ServerName = server.Name }
            ]), token));
            var client = handle.Client;
            var tools = await client.ListToolsAsync(cancellationToken: token);
            foreach (var name in new[] { "kb_list_files", "kb_outline", "kb_read", "kb_search", "kb_patch", "kb_edit_table" })
                Assert.Contains(tools, tool => tool.Name == name);

            var outline = await Call("kb_outline", new { path = "sample.md" });
            Assert.Contains("First", outline.GetRawText());
            Assert.Contains("Second", outline.GetRawText());

            var first = await Call("kb_read", new { path = "sample.md", maxElements = 1 });
            var next = first.GetProperty("nextPointer").GetString();
            Assert.False(string.IsNullOrWhiteSpace(next));
            var second = await Call("kb_read", new { path = "sample.md", pointer = next, maxElements = 1 });
            Assert.NotEqual(first.GetProperty("elements")[0].GetProperty("pointer").GetString(),
                second.GetProperty("elements")[0].GetProperty("pointer").GetString());

            await Call("kb_reindex", new { scope = "changed" });
            var found = false;
            for (var attempt = 0; attempt < 60 && !found; attempt++)
            {
                var search = await Call("kb_search", new { query = "Orchardtoken", mode = "lexical" }, allowIndexNotReady: true);
                found = search.ValueKind != JsonValueKind.Undefined &&
                    search.GetProperty("results").EnumerateArray().Any(result =>
                    result.GetRawText().Contains("sample.md", StringComparison.Ordinal));
                if (!found)
                    await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            }
            Assert.True(found, "Lexical index did not return the temporary Markdown document.");

            var read = await Call("kb_read", new { path = "sample.md", maxElements = 20 });
            var pointer = read.GetProperty("elements").EnumerateArray()
                .Single(element => element.GetProperty("kind").GetString() == "paragraph" &&
                    element.GetRawText().Contains("Orchardtoken", StringComparison.Ordinal))
                .GetProperty("pointer").GetString();
            await Call("kb_patch", new
            {
                path = "sample.md",
                operations = new[] { new { kind = "replace_element", pointer, markdown = "Updated paragraph." } }
            });
            var updated = await File.ReadAllTextAsync(source, token);
            Assert.Contains("Updated paragraph.", updated);
            Assert.Contains("Keep this paragraph.", updated);
            Assert.DoesNotContain("Orchardtoken", updated);

            async Task<JsonElement> Call(string name, object request, bool allowIndexNotReady = false)
            {
                var result = await client.CallToolAsync(name, new Dictionary<string, object?> { ["request"] = request },
                    cancellationToken: token);
                var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
                // The external index is built asynchronously; only its explicit
                // not-ready response is transient during the bounded search poll.
                if (allowIndexNotReady && result.IsError is true)
                {
                    if (result.StructuredContent is { } error && IsIndexNotReady(error))
                        return default;
                    try
                    {
                        using var errorDocument = JsonDocument.Parse(text);
                        if (IsIndexNotReady(errorDocument.RootElement))
                            return default;
                    }
                    catch (JsonException)
                    {
                        // Preserve the original assertion for unexpected error responses.
                    }
                }
                Assert.False(result.IsError is true, text);
                if (result.StructuredContent is { } structured)
                    return structured.Clone();
                using var json = JsonDocument.Parse(text);
                return json.RootElement.Clone();
            }

            static bool IsIndexNotReady(JsonElement error) =>
                error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("code", out var code) &&
                code.ValueKind == JsonValueKind.String &&
                code.GetString() == "INDEX_NOT_READY";
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
