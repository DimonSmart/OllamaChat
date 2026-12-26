using ChatClient.Api.Services.Dreaming;
using ChatClient.Domain.Models;
using Microsoft.Extensions.AI;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Api.Services.Rag;
using ChatClient.Application.Services;
using ChatClient.Infrastructure.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Microsoft.Data.Sqlite;
using DimonSmart.LocalVectorSearch.Embeddings;
using DimonSmart.LocalVectorSearchMcp.Core.Embeddings;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class DreamingTests
{
    internal static SavedChatDocument Discussion()
    {
        var chat = new SavedChatDocument { Id = Guid.NewGuid() };
        for (var i = 0; i < 15; i++)
        {
            chat.Messages.Add(new AppChatMessage($"Question {i}", DateTime.UtcNow, AppChatRole.User));
            chat.Messages.Add(new AppChatMessage($"Decision {i}", DateTime.UtcNow, AppChatRole.Assistant));
        }
        return chat;
    }

    [Fact]
    public void CandidatePreservesRecentAndRejectsBadRanges()
    {
        var chat = Discussion();
        var turns = DreamingEpisodes.Candidate(chat, []);
        Assert.Equal(12, turns.Length);
        Assert.Empty(DreamingEpisodes.Validate(turns, """{"episodes":[{"turns":[0,1,2,3],"title":"Bad","summary":"Bad"}]}"""));
        Assert.Empty(DreamingEpisodes.Validate(turns, """{"episodes":[{"turns":[1,2,3,4],"title":"A","summary":"A"},{"turns":[3,4,5],"title":"B","summary":"B"}]}"""));
        var episode = Assert.Single(DreamingEpisodes.Validate(turns,
            """{"episodes":[{"turns":[1,2,3,4,5],"title":"OAuth","summary":"Decision recorded"}]}"""));
        Assert.Equal(10, episode.MessageIds.Length);
        Assert.Equal(10, DreamingEpisodes.Source(chat, episode)!.Length);
        Assert.DoesNotContain(DreamingEpisodes.Candidate(chat, [episode]).SelectMany(t => t.Messages), m => episode.MessageIds.Contains(m.Id));
        chat.Messages[0].Content = "changed";
        Assert.Null(DreamingEpisodes.Source(chat, episode));
    }

    [Fact]
    public void NonconsecutiveTurnsShareOneMemoryWithoutHidingInterveningDiscussion()
    {
        var chat = Discussion();
        var candidate = DreamingEpisodes.Candidate(chat, []);
        var episodes = DreamingEpisodes.Validate(candidate, """
            {"episodes":[{"turns":[5,1,3],"title":"OAuth","summary":"Decision 0"},
                         {"turns":[2,6],"title":"SQL","summary":"Decision 1"}]}
            """);
        Assert.Equal(2, episodes.Length);
        var oauth = episodes[0];
        Assert.Equal(new[] { chat.Messages[0].Id,chat.Messages[1].Id,chat.Messages[4].Id,
            chat.Messages[5].Id,chat.Messages[8].Id,chat.Messages[9].Id }, oauth.MessageIds);
        Assert.Equal(oauth.MessageIds, DreamingEpisodes.Source(chat, oauth)!.Select(m => m.Id));
        Assert.DoesNotContain(DreamingEpisodes.Candidate(chat, episodes).SelectMany(t => t.Messages), m =>
            episodes.Any(e => e.MessageIds.Contains(m.Id)));
        var owners = episodes.SelectMany(e => e.MessageIds.Select(id => (id, e))).ToDictionary(x => x.id, x => x.e);
        var fragments = DreamingEpisodes.Fragments(chat.Messages.Select(m => m.Id), owners);
        Assert.Equal(new DreamingFragment(1, 3, 2), fragments[chat.Messages[0].Id]);
        Assert.Equal(new DreamingFragment(2, 3, 2), fragments[chat.Messages[4].Id]);
        Assert.Equal(new DreamingFragment(3, 3, 2), fragments[chat.Messages[8].Id]);
        Assert.Equal(new DreamingFragment(2, 2, 2), fragments[chat.Messages[10].Id]);
        Assert.Equal(5, fragments.Count);

        var input = chat.Messages.Select(m => new ChatMessage(m.Role == AppChatRole.User ? ChatRole.User : ChatRole.Assistant, m.Content)
        { MessageId = m.Id.ToString("N") }).ToArray();
        var projected = DreamingEpisodes.Project(input, episodes);
        Assert.Equal(21, projected.Count);
        Assert.DoesNotContain(projected, m => m.Text is "Decision 0" or "Decision 1" or "Decision 2" or "Decision 4" or "Decision 5");
        Assert.Contains(projected, m => m.Text == "Decision 3");
        Assert.Contains(projected, m => m.Text == "Decision 14");
        var marker = Assert.Single(projected, m => m.Role == ChatRole.System).Text;
        Assert.Equal(1, marker.Split(oauth.Id.ToString(), StringSplitOptions.None).Length - 1);
        Assert.Equal(30, chat.Messages.Count);

        // A change in the gap does not invalidate a memory, but a change
        // inside an owned fragment does. Source remains the original transcript.
        chat.Messages[6].Content = "changed unrelated conversation";
        Assert.NotNull(DreamingEpisodes.Source(chat, oauth));
        chat.Messages[4].Content = "changed source";
        Assert.Null(DreamingEpisodes.Source(chat, oauth));
    }

    [Fact]
    public void GapsAreEligibleButOwnershipAndUnknownOrdinalsAreRejected()
    {
        var chat = Discussion();
        chat.Messages[2].IsCanceled = true;
        var candidate = DreamingEpisodes.Candidate(chat, []);
        Assert.Equal(new[] { 1, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, candidate.Select(t => t.Ordinal));
        Assert.Empty(DreamingEpisodes.Validate(candidate, """
            {"episodes":[{"turns":[1,2],"title":"Invalid","summary":"Skipped turn"}]}
            """));
        Assert.Empty(DreamingEpisodes.Validate(candidate, """
            {"episodes":[{"turns":[1,1],"title":"Duplicate","summary":"Repeated"}]}
            """));
        Assert.Empty(DreamingEpisodes.Validate(candidate, """
            {"episodes":[{"turns":[1,3],"title":"A","summary":"A"},{"turns":[3,4],"title":"B","summary":"B"}]}
            """));
        var memory = Assert.Single(DreamingEpisodes.Validate(candidate, """
            {"episodes":[{"turns":[1,3],"title":"A","summary":"A"}]}
            """));
        var conflicting = memory with { Id = Guid.NewGuid() };
        Assert.Empty(DreamingEpisodes.Unambiguous([memory, conflicting]));
        Assert.Empty(DreamingEpisodes.Unambiguous([memory, memory]));
        Assert.Same(memory, Assert.Single(DreamingEpisodes.Unambiguous([memory])));
        // The same first source ID gives the same memory ID on a retry.
        var retried = Assert.Single(DreamingEpisodes.Validate(candidate, """
            {"episodes":[{"turns":[1,3],"title":"A changed title","summary":"A changed summary"}]}
            """));
        Assert.Equal(memory.Id, retried.Id);
        Assert.Equal(memory.SourceHash, retried.SourceHash);
    }

    [Fact]
    public void ProjectionRemovesOnlyMatchingCompleteUserGroups()
    {
        var chat = Discussion();
        var episode = Assert.Single(DreamingEpisodes.Validate(DreamingEpisodes.Candidate(chat, []),
            """{"episodes":[{"turns":[1,2,3,4,5],"title":"OAuth","summary":"Decision 0"}]}"""));
        var input = chat.Messages.Select(m => new ChatMessage(m.Role == AppChatRole.User ? ChatRole.User : ChatRole.Assistant, m.Content)
        { MessageId = m.Id.ToString("N") }).ToArray();
        var result = DreamingEpisodes.Project(input, [episode]);
        Assert.Equal(21, result.Count);
        Assert.Equal(ChatRole.System, result[0].Role);
        Assert.Contains("OAuth", result[0].Text);
        Assert.DoesNotContain(result, m => m.Text.Contains("Decision 0"));
        Assert.Equal("Decision 0", input[1].Text);
        Assert.Equal("Decision 14", result[^1].Text);
        Assert.Same(input[^1], result[^1]);
        var oldBoundary = input.Take(2).ToArray();
        Assert.Equal(oldBoundary, DreamingEpisodes.Project(oldBoundary, [episode]).Where(m => m.Role != ChatRole.System));
        var unrelated = new[] { new ChatMessage(ChatRole.User, "Other") { MessageId = Guid.NewGuid().ToString("N") } };
        Assert.Same(unrelated[0], Assert.Single(DreamingEpisodes.Project(unrelated, [episode]).Where(m => m.Role != ChatRole.System)));
    }

    [Fact]
    public void InterruptedTurnsAreExcludedWithoutGuessingSecrets()
    {
        var chat = Discussion();
        chat.Messages[1].IsCanceled = true;
        chat.Messages[2].Content = "api_key: this-is-a-sensitive-test-value";
        var turns = DreamingEpisodes.Candidate(chat, []);
        Assert.DoesNotContain(turns.SelectMany(t => t.Messages), m => chat.Messages.Take(2).Any(x => x.Id == m.Id));
        Assert.Contains(turns.SelectMany(t => t.Messages), m => m.Id == chat.Messages[2].Id);
        var selected = turns.Take(2).Select(t => t.Ordinal).ToArray();
        var proposal = System.Text.Json.JsonSerializer.Serialize(new
        {
            episodes = new[] { new { turns = selected, title = "Example settings", summary = "api_key: this-is-a-sensitive-test-value" } }
        });
        Assert.Single(DreamingEpisodes.Validate(turns, proposal));
        chat.Messages[0].ContextMarkEvent = new("test", DateTimeOffset.UtcNow, 0, true, chat.Messages[0].Id);
        Assert.Empty(DreamingEpisodes.Candidate(chat, []));
    }

    [Fact]
    public void ReasoningIsNotArchivedAsConversationText()
    {
        var chat = Discussion();
        chat.Messages[1].Content = "<think>unverified speculation</think>Decision";
        var episode = Assert.Single(DreamingEpisodes.Validate(DreamingEpisodes.Candidate(chat, []),
            """{"episodes":[{"turns":[1,2],"title":"Decision","summary":"Confirmed"}]}"""));
        var markdown = DreamingEpisodes.Markdown(episode, DreamingEpisodes.Source(chat, episode)!);
        Assert.DoesNotContain("unverified speculation", markdown);
        Assert.Contains("Decision", markdown);
    }

    [Fact]
    public void NoArchiveMeansNoMemoryToolSchemas()
    {
        var context = new DreamingChatContext(null!, Guid.NewGuid(), new ContextMarkProjectionSource());
        var other = AIFunctionFactory.Create(() => "ok", "other");
        var options = new ChatOptions { Tools = context.Tools().Append(other).Cast<AITool>().ToList() };
        Assert.Same(other, Assert.Single(context.Options(options)!.Tools!));
        Assert.Equal(3, options.Tools!.Count);
    }

    [Fact]
    public void ExplicitRecallRequiresOneSearchButDoesNotForceOrdinaryTurns()
    {
        var search = AIFunctionFactory.Create(() => "found", "search_memories");
        var options = new ChatOptions { Tools = [search], ToolMode = ChatToolMode.Auto };
        var user = new ChatMessage(ChatRole.User, "Recall prior decision") { MessageId = "current" };
        Assert.Same(options, DreamingChatContext.RequireRecall(options, [user], null));
        Assert.Same(options, DreamingChatContext.RequireRecall(options, [user], "old"));
        var forced = DreamingChatContext.RequireRecall(options, [user], "current");
        Assert.Equal("search_memories", Assert.IsType<RequiredChatToolMode>(forced!.ToolMode).RequiredFunctionName);
        Assert.Same(ChatToolMode.Auto, options.ToolMode);
        var call = new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call", "search_memories")]);
        var result = new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call", "fact")]);
        Assert.Same(options, DreamingChatContext.RequireRecall(options, [user, call, result], "current"));
        Assert.Same(options, DreamingChatContext.RequireRecall(options, [user, new ChatMessage(ChatRole.User, "new")], "current"));
        var providerReference = Microsoft.Agents.AI.ChatMessageExtensions.WithAgentRequestMessageSource(
            new ChatMessage(ChatRole.User, "provider reference"),
            Microsoft.Agents.AI.AgentRequestMessageSourceType.AIContextProvider, typeof(Microsoft.Agents.AI.FileMemoryProvider).FullName!);
        Assert.IsType<RequiredChatToolMode>(DreamingChatContext.RequireRecall(options, [user, providerReference], "current")!.ToolMode);
        var disabled = options.Clone();
        disabled.ToolMode = ChatToolMode.None;
        Assert.Same(disabled, DreamingChatContext.RequireRecall(disabled, [user], "current"));
    }

    [Fact]
    public async Task IndexFailureDoesNotPublishOrChangeTheTranscript()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "dreaming-failure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = Discussion();
            chat.NativeSession = new SavedChatNativeSession { SnapshotJson = "{}" };
            chat.Launch.RuntimeReference = new("SavedAgent", Guid.NewGuid().ToString("D"));
            chat.Launch.Model = new ServerModel(Guid.NewGuid(), "test");
            await repository.SaveAsync(root, chat, token);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["KnowledgeEmbeddings:ModelDirectory"] = Path.Combine(root, "unavailable-model"),
                ["KnowledgeEmbeddings:AllowModelDownload"] = "false"
            }).Build();
            using var pool = new EmbeddedEmbeddingProviderPool(config);
            var settings = new Mock<IUserSettingsService>();
            settings.Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UserSettings
            {
                SavedChats = new SavedChatsSettings { AutoSaveEnabled = true, DreamingEnabled = true, StorageRoot = root }
            });
            var model = new Mock<IChatClient>();
            model.Setup(m => m.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    """{"episodes":[{"turns":[1,2,3],"title":"Test","summary":"Done"}]}""")));
            var factory = new Mock<ILlmChatClientFactory>();
            factory.Setup(f => f.CreateAsync(It.IsAny<ServerModel>(), It.IsAny<CancellationToken>())).ReturnsAsync(model.Object);
            using var services = new ServiceCollection().AddSingleton(factory.Object).BuildServiceProvider();
            var dreaming = new DreamingService(repository, settings.Object, services.GetRequiredService<IServiceScopeFactory>(),
                pool, NullLogger<DreamingService>.Instance);
            await Assert.ThrowsAnyAsync<Exception>(() => dreaming.ConsolidateAsync(root, chat.Id, token));
            Assert.Empty(await dreaming.GetEpisodesAsync(root, chat.Id, token));
            Assert.Equal(chat.Messages.Select(m => m.Content), (await repository.GetAsync(root, chat.Id, token))!.Messages.Select(m => m.Content));
            await dreaming.DeleteChatAsync(root, chat.Id, token);
            Assert.False(Directory.Exists(Path.Combine(root, ".dreaming", chat.Id.ToString("N"))));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ReadingPublishedArchiveReleasesSqliteFileBeforeDeletion()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "dreaming-delete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = Discussion();
            chat.NativeSession = new SavedChatNativeSession { SnapshotJson = "{}" };
            chat.Launch.RuntimeReference = new("SavedAgent", Guid.NewGuid().ToString("D"));
            await repository.SaveAsync(root, chat, token);
            var episode = Assert.Single(DreamingEpisodes.Validate(DreamingEpisodes.Candidate(chat, []),
                """{"episodes":[{"turns":[1,3,5],"title":"Test","summary":"Done"}]}"""));
            var archive = Path.Combine(root, ".dreaming", chat.Id.ToString("N"));
            Directory.CreateDirectory(archive);
            await File.WriteAllTextAsync(Path.Combine(archive, "episodes.json"),
                JsonSerializer.Serialize(new[] { episode }, DreamingEpisodes.Json), token);
            await File.WriteAllTextAsync(Path.Combine(archive, episode.FileName),
                DreamingEpisodes.Markdown(episode, DreamingEpisodes.Source(chat, episode)!), token);
            var indexPath = Path.Combine(archive, "index.sqlite");
            // Minimal published-index fixture: this test exercises file ownership, not embedding quality.
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = indexPath, Pooling = false }.ToString()))
            {
                await connection.OpenAsync(token);
                using var command = connection.CreateCommand();
                command.CommandText = "create table chunks(path text, embedding_dimensions integer, embedding_model text);";
                await command.ExecuteNonQueryAsync(token);
                var profile = EmbeddedEmbeddingProvider.ProfileFor(EmbeddedModels.DefaultName);
                command.CommandText = "insert into chunks values ($path, $dimensions, $model);";
                command.Parameters.AddWithValue("$path", episode.FileName);
                command.Parameters.AddWithValue("$dimensions", profile.Dimensions);
                command.Parameters.AddWithValue("$model", profile.ModelIdentity);
                await command.ExecuteNonQueryAsync(token);
            }
            var settings = new Mock<IUserSettingsService>();
            settings.Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UserSettings
            {
                SavedChats = new SavedChatsSettings { AutoSaveEnabled = true, DreamingEnabled = true, StorageRoot = root }
            });
            using var pool = new EmbeddedEmbeddingProviderPool(new ConfigurationBuilder().Build());
            using var services = new ServiceCollection().BuildServiceProvider();
            var dreaming = new DreamingService(repository, settings.Object, services.GetRequiredService<IServiceScopeFactory>(),
                pool, NullLogger<DreamingService>.Instance);
            Assert.Equal(episode.Id, Assert.Single(await dreaming.GetEpisodesAsync(root, chat.Id, token)).Id);
            var page = Assert.IsType<DreamingRead>(await dreaming.ReadAsync(root, chat.Id, episode.Id, 0, token));
            Assert.Equal(4, page.Messages.Length);
            Assert.Equal(4, page.NextOffset);
            var rest = Assert.IsType<DreamingRead>(await dreaming.ReadAsync(root, chat.Id, episode.Id, page.NextOffset!.Value, token));
            Assert.Equal(episode.MessageIds, page.Messages.Concat(rest.Messages).Select(m => m.MessageId));
            Assert.Null(rest.NextOffset);
            // Windows refuses exclusive access if SQLite has retained a pooled file handle.
            using (File.Open(indexPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            { }
            await dreaming.DeleteChatAsync(root, chat.Id, token);
            Assert.False(Directory.Exists(archive));
            Assert.Null(await repository.GetAsync(root, chat.Id, token));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void PartialToolCallIsNotRemoved()
    {
        var chat = Discussion();
        var episode = Assert.Single(DreamingEpisodes.Validate(DreamingEpisodes.Candidate(chat, []),
            """{"episodes":[{"turns":[1,2],"title":"OAuth","summary":"Decision 0"}]}"""));
        var user = new ChatMessage(ChatRole.User, chat.Messages[0].Content) { MessageId = chat.Messages[0].Id.ToString("N") };
        var call = new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call1", "lookup")]);
        var next = new ChatMessage(ChatRole.User, "next") { MessageId = Guid.NewGuid().ToString("N") };
        Assert.Equal(new[] { user, call, next }, DreamingEpisodes.Project([user, call, next], [episode]).Where(m => m.Role != ChatRole.System));
    }
}
