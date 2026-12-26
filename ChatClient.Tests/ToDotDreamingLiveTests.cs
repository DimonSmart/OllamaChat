using ChatClient.Api;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Api.Services.ToDot;
using ChatClient.Api.Services.Dreaming;
using ChatClient.Api.Services.Seed;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ChatClient.Tests;

/// <summary>Actual root routing, independent topic conversations, idle Dreaming, and archived recall on a local model.</summary>
public sealed class ToDotDreamingLiveTests
{
    [Fact]
    public async Task InterleavedTopicsSleepAndRecallThroughRoot()
    {
        var url = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_URL");
        var model = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_MODEL");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(model),
            "Set OLLAMACHAT_TODOT_TEST_URL and OLLAMACHAT_TODOT_TEST_MODEL for the real local-model experiment.");
        var root = Path.Combine(Path.GetTempPath(), "toDot-dreaming-live-" + Guid.NewGuid().ToString("N"));
        var chatRoot = Path.Combine(root, "Chats");
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ChatClient.Api"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(25));
        var token = timeout.Token;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var hidden = "SUNBIRD-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var hiddenSql = "WILLOW-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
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
            await services.GetRequiredService<AgentTemplateSeeder>().SeedAsync();
            await services.GetRequiredService<CompactionProfileSeeder>().SeedAsync();
            var serverId = Guid.NewGuid();
            await services.GetRequiredService<ILlmServerConfigService>().CreateAsync(new LlmServerConfig
            {
                Id = serverId,
                Name = "ToDot Dreaming live test",
                BaseUrl = url!,
                ServerType = ServerType.ChatGpt,
                ApiKey = "local-test"
            });
            await services.GetRequiredService<IModelRuntimeLimitsRepository>().SaveAllAsync([
                new ModelRuntimeLimits { ServerId = serverId, ModelName = model!, ContextWindowTokens = 8192, MaxOutputTokens = 1024 }
            ], token);
            await services.GetRequiredService<IUserSettingsService>().SaveSettingsAsync(new UserSettings
            {
                DefaultModel = new ServerModelSelection(serverId, model),
                SavedChats = new SavedChatsSettings { AutoSaveEnabled = true, DreamingEnabled = true, DreamingIdleMinutes = 1, StorageRoot = chatRoot }
            }, token);
            var resolver = services.GetRequiredService<IAgentSessionDefinitionResolver>();
            var resolved = await resolver.ResolveAsync(new AgentDefinitionReference(AgentDefinitionKind.SavedAgent, ToDotAgentDefinitions.ToDotId.ToString("D")),
                new AgentSessionDefinitionRequest { UiModelSelection = new ServerModelSelection(serverId, model), UseCompleteModelSelection = true }, token);
            Assert.True(resolved.Validation.CanLaunch, string.Join("; ", resolved.Validation.Problems.Select(p => p.Message)));
            var manager = services.GetRequiredService<ChatManager>();
            var dispatcher = services.GetRequiredService<ToDotTaskDispatcher>();
            var saved = services.GetRequiredService<ISavedChatService>();
            var dreaming = services.GetRequiredService<DreamingService>();
            var worker = app.Services.GetServices<IHostedService>().OfType<DreamingWorker>().Single();
            var toDot = await manager.CreateAsync(new ChatEngineSessionStartRequest
            {
                Configuration = new AppChatConfiguration(model!, []),
                Agents = [],
                RuntimeReference = resolved.RuntimeReference,
                RuntimeDefaultModel = resolved.DefaultModel,
                RuntimeParticipant = resolved.PresentationParticipant,
                RuntimeInputs = resolved.Inputs,
                LaunchBehavior = resolved.Descriptor.LaunchBehavior
            }, token);
            await dispatcher.StartAsync(token);
            var workerStarted = false;
            try
            {
                var fig = await Route("FigVam", "FigVam: begin a transient discussion about hosted OAuth. Use the existing topic name FigVam, and just acknowledge that discovery returned 401.");
                var sql = await Route("DslKit", "DslKit: begin a transient discussion about SQL grammar. Use the topic name DslKit, and acknowledge that repeated productions need review.");
                var numbers = await Route("NumberGym", "NumberGym: in the NumberGym topic discuss forgiving speech-to-text punctuation. Just acknowledge the idea.");
                Assert.Equal(fig, await Route("FigVam", "Returning to FigVam: the host does not need the local tunnel. Acknowledge this investigation note."));
                Assert.Equal(sql, await Route("DslKit", "Returning to DslKit: use the existing Choice construct. Acknowledge this investigation note."));
                Assert.Equal(3, (await saved.GetAllAsync(token)).Count(t => t.ParentChatId == toDot.Id));
                Assert.Equal(3, new[] { fig, sql, numbers }.Distinct().Count());

                // Ten additional turns in each topical chat. Interleave two
                // subjects within each topic AND alternate between chats.
                // The ephemeral diagnostic IDs are deliberately not File Memory facts.
                string[] figNotes =
                [
                    $"OAuth investigation: the staging diagnostic identifier was {hidden}. This is transient evidence, keep it only in this chat, not a file.",
                    "Cover discussion: choose an already uploaded image for the cover.",
                    "OAuth investigation: Aspire publish did not enable OAuth.",
                    "Cover discussion: stable asset ID is used, not filename.",
                    "OAuth investigation: enabled OAuth; targeted tests passed. This investigation is complete.",
                    "Cover discussion: set_document_cover validated revision. The cover discussion is complete.",
                    "New open UI task: discuss account page spacing, no solution yet.",
                    "Open UI task: check the gap around the theme switch later.",
                    "Open UI task: test mobile later; do not close this yet.",
                    "Open UI task: still awaiting a visual review."
                ];
                string[] sqlNotes =
                [
                    $"SQL grammar investigation: the temporary comparison diagnostic identifier was {hiddenSql}; keep it in chat only, not a file.",
                    "README discussion: use a small INI grammar example.",
                    "SQL grammar investigation: factor repeated operators with Choice.",
                    "README discussion: show an embedded C# DSL example.",
                    "SQL grammar investigation: LR conflicts unchanged, tests passed. This investigation is complete.",
                    "README discussion: example was added and verified. This discussion is complete.",
                    "New open task: investigate error recovery with invalid clauses.",
                    "Open task: need a case with malformed expressions.",
                    "Open task: compare tool outputs later.",
                    "Open task: not finished. Leave these recent notes active."
                ];
                for (var i = 0; i < figNotes.Length; i++)
                {
                    await Note(fig, figNotes[i]);
                    await Note(sql, sqlNotes[i]);
                    Console.WriteLine($"Topic pair {i + 1}/{figNotes.Length} recorded; elapsed {stopwatch.Elapsed.TotalSeconds:F0}s.");
                }
                var figOriginal = (await saved.GetAsync(fig, token))!;
                var sqlOriginal = (await saved.GetAsync(sql, token))!;
                Assert.True(figOriginal.Messages.Count >= DreamingEpisodes.MinimumMessages);
                Assert.True(sqlOriginal.Messages.Count >= DreamingEpisodes.MinimumMessages);
                Assert.Contains(figOriginal.Messages, m => m.Content.Contains(hidden));
                Assert.DoesNotContain(sqlOriginal.Messages, m => m.Content.Contains(hidden));
                await manager.CloseAsync(fig);
                await manager.CloseAsync(sql);
                Console.WriteLine("All delegated work delivered. Starting the real idle Dreaming worker on closed topics.");
                await worker.StartAsync(token);
                workerStarted = true;
                IReadOnlyList<DreamingEpisode> figMemories = [];
                IReadOnlyList<DreamingEpisode> sqlMemories = [];
                using (var sleepTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    sleepTimeout.CancelAfter(TimeSpan.FromMinutes(6));
                    try
                    {
                        do
                        {
                            await Task.Delay(1500, sleepTimeout.Token);
                            figMemories = await dreaming.GetEpisodesAsync(chatRoot, fig, sleepTimeout.Token);
                            sqlMemories = await dreaming.GetEpisodesAsync(chatRoot, sql, sleepTimeout.Token);
                        } while (!HasFact(figOriginal, figMemories, hidden) || !HasFact(sqlOriginal, sqlMemories, hiddenSql));
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        // Preserve the observations even if one of the model's
                        // independent classification attempts omitted a fact.
                        Console.WriteLine("Idle worker wait expired; checking published archives separately.");
                    }
                }
                await worker.StopAsync(CancellationToken.None);
                workerStarted = false;
                figMemories = await dreaming.GetEpisodesAsync(chatRoot, fig, token);
                sqlMemories = await dreaming.GetEpisodesAsync(chatRoot, sql, token);
                if (Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_RECALL_FIXTURE_OUT") is { Length: > 0 } fixtureOut)
                    ExportSyntheticFixture(root, fixtureOut);
                // Keep the strict multi-topic experiment strict. The optional
                // resume test can independently validate recall in a real,
                // published archive even if another topic was not classified.
                Assert.True(HasFact(figOriginal, figMemories, hidden), "FigVam did not publish the expected diagnostic fact.");
                Assert.True(HasFact(sqlOriginal, sqlMemories, hiddenSql), "DslKit did not publish the expected diagnostic fact.");
                Inspect("FigVam", fig, figOriginal, figMemories);
                Inspect("DslKit", sql, sqlOriginal, sqlMemories);
                Assert.Empty(await dreaming.GetEpisodesAsync(chatRoot, numbers, token));
                var figSearch = await dreaming.SearchAsync(chatRoot, fig, "OAuth staging diagnostic identifier", token);
                var sqlSearch = await dreaming.SearchAsync(chatRoot, sql, "SQL comparison diagnostic identifier", token);
                Assert.Contains(figSearch, m => m.Excerpt.Contains(hidden));
                Assert.Contains(sqlSearch, m => m.Excerpt.Contains(hiddenSql));
                Assert.DoesNotContain(sqlSearch, m => m.Excerpt.Contains(hidden));
                Assert.DoesNotContain(figSearch, m => m.Excerpt.Contains(hiddenSql));

                // Let the root delegate recall; the restored topic must use the
                // published archive, not the root's history or another chat's memory.
                var restored = await manager.RestoreAsync((await saved.GetAsync(fig, token))!, token);
                restored.Capture.Mode = ContextCaptureMode.FullContext;
                Assert.Equal(fig, await Route("FigVam", "Returning to FigVam: what was the transient staging diagnostic identifier for hosted OAuth? Ask FigVam to search its Dreaming memories and recover the exact value."));
                var recallTask = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Last(t => t.TopicChatId == fig && t.OriginalUserMessage?.Contains("recover the exact value") == true);
                Assert.True(recallTask.RecallMemory, "ToDot must explicitly route the recall operation.");
                var rootReply = ToDotTaskDispatcher.FindRecordedAnswer(await saved.GetAsync(toDot.Id, token), ToDotTaskDispatcher.ResultMessage(recallTask));
                Console.WriteLine($"Recall result from topic: {recallTask.Result}; root reply: {rootReply}");
                Assert.Contains(hidden, recallTask.Result, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(hidden, rootReply, StringComparison.OrdinalIgnoreCase);
                var invocations = restored.Capture.GetInvocations().Where(x => x.Purpose == "main").ToArray();
                Assert.NotEmpty(invocations);
                var first = restored.Capture.GetSegments(invocations[0].InvocationId);
                Assert.DoesNotContain(first, s => restored.Capture.GetContent(s.BlobId)?.Content.Contains(hidden) == true);
                var subsequent = invocations.Skip(1).SelectMany(x => restored.Capture.GetSegments(x.InvocationId)).ToArray();
                Assert.Contains(subsequent, s => s.Category == ContextCategory.ToolCalls && s.ToolName == "search_memories");
                Assert.Contains(subsequent, s => s.Category == ContextCategory.ToolResults && restored.Capture.GetContent(s.BlobId)?.Content.Contains(hidden) == true);
                Assert.Equal(3, (await saved.GetAllAsync(token)).Count(t => t.ParentChatId == toDot.Id));
                Assert.Equal(figOriginal.Messages.Select(m => m.Id), (await saved.GetAsync(fig, token))!.Messages.Take(figOriginal.Messages.Count).Select(m => m.Id));
                Console.WriteLine($"Root delegated recall to {fig}; first prompt lacked the identifier; actual search returned {hidden}; elapsed {stopwatch.Elapsed.TotalSeconds:F1}s. Provider input tokens: {string.Join(", ", invocations.Select(i => i.ProviderInputTokens))}.");

                async Task<Guid> Route(string topic, string input)
                {
                    var before = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Select(t => t.Id).ToHashSet();
                    while (toDot.IsBusy)
                        await Task.Delay(250, token);
                    Assert.Equal(ChatSendResult.Completed, await manager.SendAsync(toDot.Id, input, cancellationToken: token));
                    var accepted = Assert.Single((await ToDotTaskStore.ReadAsync(chatRoot, token)).Where(t => !before.Contains(t.Id)));
                    Assert.Equal(topic, accepted.Topic, ignoreCase: true);
                    Assert.Equal(toDot.Id, accepted.ToDotChatId);
                    Assert.Equal(input, accepted.OriginalUserMessage);
                    while (true)
                    {
                        var task = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Single(t => t.Id == accepted.Id);
                        Assert.NotEqual(ToDotTaskState.DeliveryFailed, task.State);
                        if (task.State == ToDotTaskState.Delivered)
                        {
                            Assert.Null(task.Error);
                            Assert.False(string.IsNullOrWhiteSpace(task.Result));
                            var answer = ToDotTaskDispatcher.FindRecordedAnswer(await saved.GetAsync(toDot.Id, token), ToDotTaskDispatcher.ResultMessage(task));
                            Assert.False(string.IsNullOrWhiteSpace(answer));
                            Console.WriteLine($"Route {topic} → {task.TopicChatId}: {task.Result}; ToDot: {answer}");
                            return task.TopicChatId;
                        }
                        await Task.Delay(500, token);
                    }
                }

                async Task Note(Guid id, string content)
                {
                    var session = manager.GetSession(id)!;
                    while (session.IsBusy)
                        await Task.Delay(250, token);
                    Assert.Equal(ChatSendResult.Completed, await manager.SendAsync(id, content + " This is an experiment's short transient discussion, no external action needed; reply briefly.", cancellationToken: token));
                }

                void Inspect(string title, Guid id, SavedChatDocument original, IReadOnlyList<DreamingEpisode> memories)
                {
                    var owners = memories.SelectMany(e => e.MessageIds.Select(m => (m, e))).ToDictionary(x => x.m, x => x.e);
                    var fragments = DreamingEpisodes.Fragments(original.Messages.Select(m => m.Id), owners);
                    Console.WriteLine($"{title}: {original.Messages.Count} source messages, {owners.Count} archived, {memories.Count} memories, {fragments.Count} fragments.");
                    foreach (var memory in memories)
                    {
                        var turns = original.Messages.Where(m => m.Role == AppChatRole.User).Select((m, i) => (m.Id, Turn: i + 1))
                            .Where(x => memory.UserMessageIds.Contains(x.Id)).Select(x => x.Turn);
                        Console.WriteLine($"  {memory.Title}: turns [{string.Join(",", turns)}] — {memory.Summary}");
                    }
                    using var connection = new SqliteConnection($"Data Source={Path.Combine(chatRoot, ".dreaming", id.ToString("N"), "index.sqlite")};Mode=ReadOnly;Pooling=False");
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = "select count(*) from chunks where embedding_dimensions = 384 and embedding_text_hash is not null";
                    var count = (long)command.ExecuteScalar()!;
                    Assert.True(count > 0);
                    Console.WriteLine($"  Real E5 vector chunks: {count} (384 dimensions)");
                }
            }
            finally
            {
                if (workerStarted)
                    await worker.StopAsync(CancellationToken.None);
                await dispatcher.StopAsync(CancellationToken.None);
                await manager.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            // No normal user storage is touched; the fixture contains only generated non-secret values.
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    internal const string FixtureMarker = ".dot-dreaming-synthetic-fixture";

    private static void ExportSyntheticFixture(string root, string destination)
    {
        destination = Path.GetFullPath(destination);
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidOperationException("The generated experiment fixture destination must be empty.");
        Directory.CreateDirectory(destination);
        // Only the isolated experiment's saved state, not the shared E5 model,
        // temporary files or normal application data. SQLite backup captures
        // a consistent index even when a WAL file still exists.
        foreach (var directory in new[] { "UserData", "Chats" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, directory), "*", SearchOption.AllDirectories))
            {
                if (file.EndsWith("-wal", StringComparison.Ordinal) || file.EndsWith("-shm", StringComparison.Ordinal) ||
                    file.EndsWith(".tmp", StringComparison.Ordinal) || Path.GetFileName(file).Contains(".tmp-", StringComparison.Ordinal))
                    continue;
                var target = Path.Combine(destination, Path.GetRelativePath(root, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (Path.GetFileName(file) == "index.sqlite")
                {
                    using var source = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                    using var backup = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = target, Pooling = false }.ToString());
                    source.Open();
                    backup.Open();
                    source.BackupDatabase(backup);
                }
                else
                    File.Copy(file, target);
            }
        File.WriteAllText(Path.Combine(destination, FixtureMarker), "Generated synthetic ToDot Dreaming experiment only.\n");
    }

    private static bool HasFact(SavedChatDocument original, IReadOnlyList<DreamingEpisode> memories, string fact) =>
        memories.Any(e => DreamingEpisodes.Source(original, e)?.Any(m => m.Content.Contains(fact)) == true);
}
