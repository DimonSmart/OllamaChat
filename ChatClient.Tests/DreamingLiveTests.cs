using ChatClient.Api;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Api.Services.Dreaming;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Data.Sqlite;
using ChatClient.Api.Services.Rag;
using DimonSmart.LocalVectorSearch;
using DimonSmart.LocalVectorSearch.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Search;

namespace ChatClient.Tests;

/// <summary>Real model, real saved Harness session, real embedded vector index, captured model input.</summary>
public sealed class DreamingLiveTests
{
    [Fact]
    public async Task ThirtyMessagesAreArchivedAndAHiddenFactIsRecoveredThroughSearch()
    {
        var url = Environment.GetEnvironmentVariable("OLLAMACHAT_DREAMING_TEST_URL");
        var model = Environment.GetEnvironmentVariable("OLLAMACHAT_DREAMING_TEST_MODEL");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(model),
            "Set OLLAMACHAT_DREAMING_TEST_URL and OLLAMACHAT_DREAMING_TEST_MODEL to run the real local model experiment.");
        var root = Path.Combine(Path.GetTempPath(), "dreaming-live-" + Guid.NewGuid().ToString("N"));
        var chatRoot = Path.Combine(root, "Chats");
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ChatClient.Api"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(12));
        var token = timeout.Token;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var hidden = "NIGHTJAR-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = source, EnvironmentName = "Development" });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:RootPath"] = root,
                ["KnowledgeEmbeddings:ModelDirectory"] = Environment.GetEnvironmentVariable("OLLAMACHAT_DREAMING_EMBEDDING_DIR") ?? Path.Combine(root, "embedding")
            });
            builder.Services.AddApplicationServices(builder.Configuration, builder.Environment);
            await using var app = builder.Build();
            await using var scope = app.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var serverId = Guid.NewGuid();
            await services.GetRequiredService<ILlmServerConfigService>().CreateAsync(new LlmServerConfig
            {
                Id = serverId,
                Name = "Dreaming live test",
                BaseUrl = url!,
                ServerType = ServerType.ChatGpt,
                ApiKey = "local-test"
            });
            await services.GetRequiredService<IModelRuntimeLimitsRepository>().SaveAllAsync([
                new ModelRuntimeLimits { ServerId = serverId, ModelName = model!, ContextWindowTokens = 8192, MaxOutputTokens = 1300 }
            ], token);
            await services.GetRequiredService<IUserSettingsService>().SaveSettingsAsync(new UserSettings
            {
                DefaultModel = new ServerModelSelection(serverId, model),
                SavedChats = new SavedChatsSettings { AutoSaveEnabled = true, DreamingEnabled = true, DreamingIdleMinutes = 1, StorageRoot = chatRoot }
            }, token);
            var template = new AgentTemplateDefinition
            {
                AgentName = "Dreaming experiment",
                Summary = "Concise software development assistant",
                Content = "For project notes, respond briefly with Noted. When asked a question about a previous discussion and the answer is not in context, call search_memories, do not merely say you will search. Verify with original messages if necessary. Do not invent identifiers.",
                Temperature = 0
            };
            await services.GetRequiredService<IAgentTemplateService>().CreateAsync(template);
            var resolved = await services.GetRequiredService<IAgentSessionDefinitionResolver>().ResolveAsync(
                new AgentDefinitionReference(AgentDefinitionKind.SavedAgent, template.Id.ToString("D")),
                new AgentSessionDefinitionRequest { UiModelSelection = new ServerModelSelection(serverId, model), UseCompleteModelSelection = true }, token);
            Assert.True(resolved.Validation.CanLaunch, string.Join("; ", resolved.Validation.Problems.Select(p => p.Message)));
            var manager = services.GetRequiredService<ChatManager>();
            var saved = services.GetRequiredService<ISavedChatService>();
            var dreaming = services.GetRequiredService<DreamingService>();
            var chat = await manager.CreateAsync(new ChatEngineSessionStartRequest
            {
                Configuration = new AppChatConfiguration(model!, []),
                Agents = [],
                RuntimeReference = resolved.RuntimeReference,
                RuntimeDefaultModel = resolved.DefaultModel,
                RuntimeParticipant = resolved.PresentationParticipant,
                RuntimeInputs = resolved.Inputs,
                LaunchBehavior = resolved.Descriptor.LaunchBehavior
            }, token);
            string[] requests =
            [
                "FigVam: ChatGPT cannot connect to our hosted MCP endpoint. Start OAuth diagnosis.",
                "Discovery returns HTTP 401. The local tunnel isn't the cause.",
                $"We found the Aspire OAuth configuration issue. The staging diagnostic identifier for this fix is {hidden}. Record that locally.",
                "Enabled OAuth and persisted signing and encryption keys in the existing volume.",
                "Fifty targeted tests passed. The OAuth change is merged; the hosted deploy still needs verification. Close this investigation.",
                "DslKit: next task, simplify the SQL grammar without changing productions.",
                "Use the existing Choice construct rather than adding new syntax.",
                "Factor optional clauses and use Repeat in list definitions.",
                "SQL modules fell from 1865 lines to 1715; all nine grammar configurations preserved conflict records.",
                "1186 tests passed and the refactoring PR merged. Close the SQL grammar task.",
                "New unrelated topic: add an icon for copying the document URL.",
                "The copy icon should show a check on success.",
                "Use a 24 pixel button. Keep this design note in the current discussion.",
                "Make the icon accessible, with a clear label.",
                "The icon still needs a mobile visual check. Leave this task open."
            ];
            try
            {
                foreach (var request in requests)
                {
                    Assert.Equal(ChatSendResult.Completed, await manager.SendAsync(chat.Id, request, cancellationToken: token));
                    Console.WriteLine($"Turn {Array.IndexOf(requests, request) + 1}: {chat.Runtime.Messages.Last(m => m.Role == AppChatRole.Assistant).Content}");
                }

                var original = (await saved.GetAsync(chat.Id, token))!;
                Assert.Equal(30, original.Messages.Count(m => m.Role is AppChatRole.User or AppChatRole.Assistant));
                var id = chat.Id;
                var worker = app.Services.GetServices<IHostedService>().OfType<DreamingWorker>().Single();
                await worker.StartAsync(token);
                IReadOnlyList<DreamingEpisode> episodes;
                try
                {
                    using var sleepTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    sleepTimeout.CancelAfter(TimeSpan.FromMinutes(4));
                    do
                    {
                        await Task.Delay(1000, sleepTimeout.Token);
                        episodes = await dreaming.GetEpisodesAsync(chatRoot, id, sleepTimeout.Token);
                    } while (episodes.Count == 0);
                }
                finally { await worker.StopAsync(CancellationToken.None); }
                Assert.Contains(episodes, e => DreamingEpisodes.Source(original, e)!.Any(m => m.Content.Contains(hidden)));
                Console.WriteLine($"Archived {episodes.Sum(e => e.MessageIds.Length)} of 30 messages in {episodes.Count} episodes");
                var search = await dreaming.SearchAsync(chatRoot, id, "hosted MCP authorization diagnostic identifier", token);
                Assert.NotEmpty(search);
                Assert.Empty(await dreaming.SearchAsync(chatRoot, Guid.NewGuid(), "OAuth", token));
                var target = episodes.Single(e => DreamingEpisodes.Source(original, e)!.Any(m => m.Content.Contains(hidden)));
                Assert.Contains(search, h => h.EpisodeId == target.Id);
                Assert.NotNull(await dreaming.ReadAsync(chatRoot, id, target.Id, 0, token));
                var archive = Path.Combine(chatRoot, ".dreaming", id.ToString("N"));
                Assert.True(File.Exists(Path.Combine(archive, "index.sqlite")));
                using (var connection = new SqliteConnection($"Data Source={Path.Combine(archive, "index.sqlite")};Mode=ReadOnly;Pooling=False"))
                {
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = "select count(*) from chunks where embedding_dimensions = 384 and embedding_text_hash is not null";
                    var count = (long)command.ExecuteScalar()!;
                    Assert.True(count > 0);
                    Console.WriteLine($"Real E5 vector chunks: {count} (384 dimensions)");
                }
                var pool = services.GetRequiredService<EmbeddedEmbeddingProviderPool>();
                await using (var library = KnowledgeBase.Open(new KnowledgeBaseOptions(archive, Path.Combine(archive, "index.sqlite"))
                {
                    Include = episodes.Select(e => e.FileName).ToArray(),
                    Embedding = EmbeddedEmbeddingProvider.ProfileFor(EmbeddedModels.DefaultName)
                }, pool.Get(EmbeddedModels.DefaultName)))
                {
                    var semantic = await library.RetrieveAsync(new("почему не удавалось авторизоваться у сервера MCP", SearchMode.Semantic, 5), token);
                    Assert.Null(semantic.Warning);
                    Assert.Contains(semantic.Results, hit => hit.Match.Path == target.FileName);
                    Console.WriteLine($"Semantic-only cross-language search returned {semantic.Results.Count} real vector matches");
                }
                Console.WriteLine("Index and source validated, reopening chat");
                await manager.CloseAsync(id);
                chat = await manager.RestoreAsync((await saved.GetAsync(id, token))!, token);
                chat.Capture.Mode = ContextCaptureMode.FullContext;
                Assert.Equal(ChatSendResult.Completed, await manager.SendAsync(id,
                    "What was the staging diagnostic identifier for the FigVam hosted OAuth issue we resolved earlier? Look in your archived memories and recover it from the previous discussion.", cancellationToken: token));
                var invocations = chat.Capture.GetInvocations().Where(x => x.Purpose == "main").ToArray();
                Assert.NotEmpty(invocations);
                var first = chat.Capture.GetSegments(invocations[0].InvocationId);
                Assert.DoesNotContain(first, s => chat.Capture.GetContent(s.BlobId)?.Content.Contains(hidden) == true);
                Assert.Contains(first, s => chat.Capture.GetContent(s.BlobId)?.Content.Contains("Dreaming archived complete") == true);
                Console.WriteLine($"Recall first prompt tool schemas: {string.Join(", ", first.Where(s => s.Category == ContextCategory.ToolDefinitions).Select(s => s.ToolName))}");
                Console.WriteLine($"Recall assistant: {chat.Runtime.Messages.Last(m => m.Role == AppChatRole.Assistant).Content}");
                var subsequent = invocations.Skip(1).SelectMany(x => chat.Capture.GetSegments(x.InvocationId)).ToArray();
                Assert.Contains(subsequent, s => s.Category == ContextCategory.ToolCalls && s.ToolName == "search_memories");
                Assert.Contains(subsequent, s => s.Category == ContextCategory.ToolResults && chat.Capture.GetContent(s.BlobId)?.Content.Contains(hidden) == true);
                var answer = chat.Runtime.Messages.Last(m => m.Role == AppChatRole.Assistant).Content;
                Assert.Contains(hidden, answer, StringComparison.OrdinalIgnoreCase);
                var finalDocument = (await saved.GetAsync(id, token))!;
                Assert.Equal(original.Messages.Select(m => m.Id), finalDocument.Messages.Take(original.Messages.Count).Select(m => m.Id));
                Assert.True(finalDocument.Messages.Count >= 32);
                Console.WriteLine($"Recall: {answer}; expected {hidden}; initial prompt had no answer; search tool provided it.");
                Console.WriteLine($"Recall model input tokens: {string.Join(", ", invocations.Select(i => i.ProviderInputTokens))}; elapsed: {stopwatch.Elapsed.TotalSeconds:F1}s.");
                await manager.CloseAsync(id);
                await saved.DeleteAsync(id, token);
                Assert.False(Directory.Exists(archive));
            }
            finally { await manager.StopAsync(CancellationToken.None); }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
