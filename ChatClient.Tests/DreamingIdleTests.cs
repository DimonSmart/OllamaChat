using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Api.Services.Dreaming;
using ChatClient.Api.Services.Rag;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Repositories;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ChatClient.Tests;

public sealed class DreamingIdleTests
{
    [Fact]
    public async Task WorkerWaitsExactlyConfiguredPauseAndACompletedTurnRestartsIt()
    {
        await using var fixture = new IdleFixture();
        var token = TestContext.Current.CancellationToken;
        var chat = fixture.CreateChat();
        await fixture.Repository.SaveAsync(fixture.Root, chat, token);

        // Metadata edits do not restart the inactivity timer.
        await fixture.Repository.UpdateAsync(fixture.Root, chat.Id, current =>
        {
            current.Title = "Renamed";
            current.UpdatedAtUtc = current.ActivityAtUtc.AddMinutes(10);
            return current;
        }, token);

        fixture.Clock.Now = new DateTimeOffset(chat.ActivityAtUtc.AddMinutes(15).AddTicks(-1));
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(0, fixture.ModelCalls);
        fixture.Clock.Now = fixture.Clock.Now.AddTicks(1);
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(1, fixture.ModelCalls);
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(1, fixture.ModelCalls);

        await fixture.CompleteNewTurn(chat, token);
        fixture.Clock.Now = fixture.Clock.Now.AddMinutes(14);
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(1, fixture.ModelCalls);

        // Settings are read on each scan, not only when the worker starts.
        fixture.Settings.SavedChats.DreamingIdleMinutes = 10;
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(2, fixture.ModelCalls);
    }

    [Fact]
    public async Task WorkerRetriesTransientFailureWithoutAnotherUserTurn()
    {
        await using var fixture = new IdleFixture();
        var token = TestContext.Current.CancellationToken;
        var chat = fixture.CreateChat();
        await fixture.Repository.SaveAsync(fixture.Root, chat, token);
        fixture.Clock.Now = fixture.Clock.Now.AddMinutes(15);
        fixture.Response = () => throw new IOException("Model temporarily unavailable.");
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(1, fixture.ModelCalls);
        fixture.Response = IdleFixture.EmptyResponse;
        fixture.Clock.Now = fixture.Clock.Now.AddSeconds(30);
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(2, fixture.ModelCalls);
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(2, fixture.ModelCalls);
    }

    [Fact]
    public async Task WorkerDefersAStaleCatalogueVersionWithoutInference()
    {
        await using var fixture = new IdleFixture();
        var token = TestContext.Current.CancellationToken;
        var chat = fixture.CreateChat();
        await fixture.Repository.SaveAsync(fixture.Root, chat, token);
        var oldActivity = chat.ActivityAtUtc;
        fixture.Clock.Now = fixture.Clock.Now.AddMinutes(15);
        await fixture.CompleteNewTurn(chat, token);

        Assert.Null(await fixture.Dreaming.ConsolidateAsync(fixture.Root, chat.Id, token, oldActivity));
        Assert.Equal(0, fixture.ModelCalls);
    }

    [Fact]
    public async Task NewMessagesDuringInferenceDiscardProposalAndWaitAgain()
    {
        await using var fixture = new IdleFixture();
        var token = TestContext.Current.CancellationToken;
        var chat = fixture.CreateChat();
        await fixture.Repository.SaveAsync(fixture.Root, chat, token);
        fixture.Clock.Now = fixture.Clock.Now.AddMinutes(15);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ChatResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Response = () =>
        {
            started.TrySetResult();
            return release.Task;
        };

        var scan = fixture.Worker.ScanOnceAsync(token);
        try
        {
            await started.Task.WaitAsync(token);
            await fixture.CompleteNewTurn(chat, token);
        }
        finally
        {
            release.TrySetResult(Proposal());
            await scan;
        }
        // No index is configured: a stale proposal must not even stage Markdown.
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".dreaming", chat.Id.ToString("N"))));
        Assert.Equal(1, fixture.ModelCalls);
        fixture.Response = IdleFixture.EmptyResponse;
        fixture.Clock.Now = fixture.Clock.Now.AddMinutes(15).AddTicks(-1);
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(1, fixture.ModelCalls);
        fixture.Clock.Now = fixture.Clock.Now.AddTicks(1);
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(2, fixture.ModelCalls);
    }

    [Fact]
    public async Task RaisingInactivityThresholdDuringInferenceDefersPublication()
    {
        await using var fixture = new IdleFixture();
        var token = TestContext.Current.CancellationToken;
        var chat = fixture.CreateChat();
        await fixture.Repository.SaveAsync(fixture.Root, chat, token);
        fixture.Clock.Now = fixture.Clock.Now.AddMinutes(15);
        fixture.Response = () =>
        {
            fixture.Settings.SavedChats.DreamingIdleMinutes = 30;
            return Task.FromResult(Proposal());
        };
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(1, fixture.ModelCalls);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".dreaming", chat.Id.ToString("N"))));
        fixture.Response = IdleFixture.EmptyResponse;
        fixture.Clock.Now = fixture.Clock.Now.AddMinutes(15);
        await fixture.Worker.ScanOnceAsync(token);
        Assert.Equal(2, fixture.ModelCalls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1441)]
    public void InvalidConfigurationNeverMakesDreamingEligible(int minutes)
    {
        var config = new SavedChatsSettings { DreamingEnabled = true, DreamingIdleMinutes = minutes };
        Assert.False(DreamingIdlePolicy.TryGetCutoff(config, DateTime.UtcNow, out _));
    }

    private static ChatResponse Proposal() => new(new ChatMessage(ChatRole.Assistant,
        """{"episodes":[{"turns":[1,2],"title":"Old discussion","summary":"Completed"}]}"""));

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class IdleFixture : IAsyncDisposable
    {
        private readonly EmbeddedEmbeddingProviderPool pool;
        private readonly ServiceProvider services;
        private readonly ChatManager manager;
        public string Root { get; } = Directory.CreateTempSubdirectory("dreaming-idle-").FullName;
        public MutableClock Clock { get; } = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        public FileSavedChatRepository Repository { get; } = new(NullLogger<FileSavedChatRepository>.Instance);
        public UserSettings Settings { get; }
        public DreamingWorker Worker { get; }
        public DreamingService Dreaming { get; }
        public int ModelCalls { get; private set; }
        public Func<Task<ChatResponse>> Response { get; set; } = EmptyResponse;

        public IdleFixture()
        {
            Settings = new UserSettings
            {
                SavedChats = new SavedChatsSettings { AutoSaveEnabled = true, DreamingEnabled = true, StorageRoot = Root }
            };
            var settings = new Mock<IUserSettingsService>();
            settings.Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Settings);
            var model = new Mock<IChatClient>();
            model.Setup(m => m.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    ModelCalls++;
                    return Response();
                });
            var factory = new Mock<ILlmChatClientFactory>();
            factory.Setup(f => f.CreateAsync(It.IsAny<ServerModel>(), It.IsAny<CancellationToken>())).ReturnsAsync(model.Object);
            services = new ServiceCollection().AddSingleton(factory.Object).BuildServiceProvider();
            var scopes = services.GetRequiredService<IServiceScopeFactory>();
            manager = new ChatManager(scopes, NullLogger<ChatManager>.Instance);
            pool = new EmbeddedEmbeddingProviderPool(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["KnowledgeEmbeddings:AllowModelDownload"] = "false",
                ["KnowledgeEmbeddings:ModelDirectory"] = Path.Combine(Root, "unavailable-model")
            }).Build());
            Dreaming = new DreamingService(Repository, settings.Object, scopes, pool, NullLogger<DreamingService>.Instance, manager, Clock);
            Worker = new DreamingWorker(Dreaming, Repository, settings.Object, manager, NullLogger<DreamingWorker>.Instance, Clock);
        }

        public static Task<ChatResponse> EmptyResponse() =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, """{"episodes":[]}""")));

        public SavedChatDocument CreateChat()
        {
            var chat = DreamingTests.Discussion();
            chat.CreatedAtUtc = chat.UpdatedAtUtc = Clock.Now.UtcDateTime;
            chat.LastActivityAtUtc = chat.UpdatedAtUtc;
            chat.NativeSession = new SavedChatNativeSession { SnapshotJson = "{}" };
            chat.Launch.AgentName = "Test";
            chat.Launch.RuntimeReference = new("SavedAgent", Guid.NewGuid().ToString("D"));
            chat.Launch.Model = new ServerModel(Guid.NewGuid(), "test");
            return chat;
        }

        public async Task CompleteNewTurn(SavedChatDocument chat, CancellationToken token)
        {
            chat.Messages.Add(new AppChatMessage("New request", Clock.Now.UtcDateTime, AppChatRole.User));
            chat.Messages.Add(new AppChatMessage("New answer", Clock.Now.UtcDateTime, AppChatRole.Assistant));
            chat.LastActivityAtUtc = chat.UpdatedAtUtc = Clock.Now.UtcDateTime;
            await Repository.SaveCheckpointAsync(Root, chat, token);
        }

        public async ValueTask DisposeAsync()
        {
            Worker.Dispose();
            await manager.DisposeAsync();
            await services.DisposeAsync();
            pool.Dispose();
            Directory.Delete(Root, true);
        }
    }
}
