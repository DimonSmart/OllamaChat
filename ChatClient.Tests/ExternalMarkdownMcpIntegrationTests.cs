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
        var modelCache = Environment.GetEnvironmentVariable("OLLAMACHAT_TEST_LOCAL_VECTOR_MODEL_CACHE");
        Assert.False(string.IsNullOrWhiteSpace(modelCache), "Prepare the pinned embedded E5 model and set OLLAMACHAT_TEST_LOCAL_VECTOR_MODEL_CACHE.");
        var root = Directory.CreateTempSubdirectory("ollamachat-markdown-mcp-").FullName;
        try
        {
            var source = Path.Combine(root, "sample.md");
            var yaml = Path.Combine(root, "test-config.yml");
            await File.WriteAllTextAsync(source, "# First\n\nOrchardtoken: Schedule automatic backups of your database to external storage.\n\n# Second\n\nKeep this paragraph.\n", token);
            await File.WriteAllTextAsync(Path.Combine(root, "cats.md"), "# Cats\nThe cat sleeps beside a sunny window.\n", token);
            await File.WriteAllTextAsync(yaml, "knowledgeBase:\n  allowWrites: true\n", token);
            var server = new McpServerConfig
            {
                Id = Guid.NewGuid(),
                Name = "External Markdown",
                Command = Environment.GetEnvironmentVariable("OLLAMACHAT_TEST_LOCAL_VECTOR_SEARCH_MCP"),
                Arguments = ["--project-root", root, "--config", yaml, "--embedding-provider", "embedded", "--embedding-model", "multilingual-e5-small", "--model-directory", modelCache!, "--no-model-download", "--search-mode", "semantic", "--no-watch-files"],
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
            JsonElement status = default;
            var ready = false;
            for (var attempt = 0; attempt < 120; attempt++)
            {
                status = await Call("kb_status");
                if (status.TryGetProperty("indexing", out var indexing) && indexing.ValueKind == JsonValueKind.Object &&
                    !indexing.GetProperty("isRunning").GetBoolean() &&
                    indexing.TryGetProperty("last", out var last) && last.ValueKind == JsonValueKind.Object)
                {
                    Assert.Equal("succeeded", last.GetProperty("outcome").GetString());
                    ready = true;
                    break;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            }
            Assert.True(ready, $"The embedded index did not finish: {status.GetRawText()}");
            Assert.Equal("embedded", status.GetProperty("embeddingProvider").GetString());
            Assert.Equal("vector-enabled", status.GetProperty("indexMode").GetString());
            Assert.Equal(384, status.GetProperty("embeddingDimensions").GetInt32());
            Assert.StartsWith("e5-small:", status.GetProperty("embeddingModel").GetString());
            Assert.Equal(2, status.GetProperty("project").GetProperty("documents").GetInt32());
            Assert.True(status.GetProperty("project").GetProperty("chunks").GetInt32() >= 2);

            // The query shares no English terms with the documents. Semantic mode does
            // not fall back to lexical retrieval when the embedding provider is unavailable.
            var search = await Call("kb_search", new { query = "Как настроить резервное копирование базы данных?", mode = "semantic", topK = 5 });
            Assert.True(!search.TryGetProperty("warning", out var warning) || warning.ValueKind == JsonValueKind.Null);
            var results = search.GetProperty("results").EnumerateArray().ToArray();
            Assert.NotEmpty(results);
            Assert.Equal("sample.md", results[0].GetProperty("path").GetString());
            Assert.All(results, result => Assert.Equal("semantic", result.GetProperty("searchMode").GetString()));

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

            async Task<JsonElement> Call(string name, object? request = null)
            {
                var arguments = request is null ? new Dictionary<string, object?>() : new Dictionary<string, object?> { ["request"] = request };
                var result = await client.CallToolAsync(name, arguments,
                    cancellationToken: token);
                var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
                Assert.False(result.IsError is true, text);
                if (result.StructuredContent is { } structured)
                    return structured.Clone();
                using var json = JsonDocument.Parse(text);
                return json.RootElement.Clone();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
