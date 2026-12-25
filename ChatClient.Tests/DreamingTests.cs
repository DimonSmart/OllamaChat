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
        Assert.Empty(DreamingEpisodes.Validate(turns, """{"episodes":[{"first":0,"last":3,"title":"Bad","summary":"Bad"}]}"""));
        Assert.Empty(DreamingEpisodes.Validate(turns, """{"episodes":[{"first":1,"last":4,"title":"A","summary":"A"},{"first":3,"last":5,"title":"B","summary":"B"}]}"""));
        var episode = Assert.Single(DreamingEpisodes.Validate(turns,
            """{"episodes":[{"first":1,"last":5,"title":"OAuth","summary":"Decision recorded"}]}"""));
        Assert.Equal(10, episode.MessageIds.Length);
        Assert.Equal(10, DreamingEpisodes.Source(chat, episode)!.Length);
        Assert.DoesNotContain(DreamingEpisodes.Candidate(chat, [episode]).SelectMany(t => t.Messages), m => episode.MessageIds.Contains(m.Id));
        chat.Messages[0].Content = "changed";
        Assert.Null(DreamingEpisodes.Source(chat, episode));
    }

    [Fact]
    public void ProjectionRemovesOnlyMatchingCompleteUserGroups()
    {
        var chat = Discussion();
        var episode = Assert.Single(DreamingEpisodes.Validate(DreamingEpisodes.Candidate(chat, []),
            """{"episodes":[{"first":1,"last":5,"title":"OAuth","summary":"Decision 0"}]}"""));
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
    public void InterruptedAndCredentialBearingTurnsAreNotArchived()
    {
        var chat = Discussion();
        chat.Messages[1].IsCanceled = true;
        chat.Messages[2].Content = "api_key: this-is-a-sensitive-test-value";
        var turns = DreamingEpisodes.Candidate(chat, []);
        Assert.DoesNotContain(turns.SelectMany(t => t.Messages), m => chat.Messages.Take(4).Any(x => x.Id == m.Id));
        chat.Messages[0].ContextMarkEvent = new("test", DateTimeOffset.UtcNow, 0, true, chat.Messages[0].Id);
        Assert.Empty(DreamingEpisodes.Candidate(chat, []));
    }

    [Fact]
    public void ReasoningIsNotArchivedAsConversationText()
    {
        var chat = Discussion();
        chat.Messages[1].Content = "<think>unverified speculation</think>Decision";
        var episode = Assert.Single(DreamingEpisodes.Validate(DreamingEpisodes.Candidate(chat, []),
            """{"episodes":[{"first":1,"last":2,"title":"Decision","summary":"Confirmed"}]}"""));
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
                    """{"episodes":[{"first":1,"last":3,"title":"Test","summary":"Done"}]}""")));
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
                """{"episodes":[{"first":1,"last":2,"title":"Test","summary":"Done"}]}"""));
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
            Assert.NotNull(await dreaming.ReadAsync(root, chat.Id, episode.Id, 0, token));
            // Windows refuses exclusive access if SQLite has retained a pooled file handle.
            using (File.Open(indexPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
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
            """{"episodes":[{"first":1,"last":2,"title":"OAuth","summary":"Decision 0"}]}"""));
        var user = new ChatMessage(ChatRole.User, chat.Messages[0].Content) { MessageId = chat.Messages[0].Id.ToString("N") };
        var call = new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call1", "lookup")]);
        var next = new ChatMessage(ChatRole.User, "next") { MessageId = Guid.NewGuid().ToString("N") };
        Assert.Equal(new[] { user, call, next }, DreamingEpisodes.Project([user, call, next], [episode]).Where(m => m.Role != ChatRole.System));
    }
}
