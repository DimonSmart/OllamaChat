using ChatClient.Api;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Api.Services.ToDot;
using ChatClient.Api.Services.Dreaming;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Text.RegularExpressions;

namespace ChatClient.Tests;

/// <summary>Resume the actual synthetic checkpoint of a multi-topic experiment after sleep.</summary>
public sealed class ToDotDreamingRecallResumeTests
{
    [Fact]
    public async Task ReopenSavedExperimentAndRecallThroughToDot()
    {
        var fixture = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_RECALL_FIXTURE");
        var source = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_SOURCE") ??
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ChatClient.Api"));
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(fixture), "Set the isolated generated experiment fixture.");
        Assert.True(File.Exists(Path.Combine(fixture!, ToDotDreamingLiveTests.FixtureMarker)), "Only a generated synthetic experiment fixture may be resumed.");
        var root = Path.Combine(Path.GetTempPath(), "toDot-recall-resume-" + Guid.NewGuid().ToString("N"));
        var chatRoot = Path.Combine(root, "Chats");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        try
        {
            // Operate on a copy of the synthetic fixture, never the source.
            foreach (var file in Directory.EnumerateFiles(fixture!, "*", SearchOption.AllDirectories))
            {
                var path = Path.Combine(root, Path.GetRelativePath(fixture!, file));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(file, path);
            }

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = source,
                EnvironmentName = "Development"
            });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:RootPath"] = root,
                ["KnowledgeEmbeddings:ModelDirectory"] = Environment.GetEnvironmentVariable("OLLAMACHAT_DREAMING_EMBEDDING_DIR")
            });
            builder.Services.AddApplicationServices(builder.Configuration, builder.Environment);
            await using var app = builder.Build();
            await using var scope = app.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var settingsService = services.GetRequiredService<IUserSettingsService>();
            var settings = await settingsService.GetSettingsAsync(token);
            settings.SavedChats.StorageRoot = chatRoot;
            settings.WorkspacesRoot = Path.Combine(root, "Workspaces");
            await settingsService.SaveSettingsAsync(settings, token);
            var serverService = services.GetRequiredService<ILlmServerConfigService>();
            var server = await serverService.GetByIdAsync(settings.DefaultModel.ServerId!.Value);
            Assert.NotNull(server);
            // The same small model must be running; its local port may change.
            server.BaseUrl = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_URL") ?? server.BaseUrl;
            Assert.True(Uri.TryCreate(server.BaseUrl, UriKind.Absolute, out var uri) && uri.IsLoopback);
            await serverService.UpdateAsync(server);
            var saved = services.GetRequiredService<ISavedChatService>();
            var manager = services.GetRequiredService<ChatManager>();
            var dispatcher = services.GetRequiredService<ToDotTaskDispatcher>();
            var dreaming = services.GetRequiredService<DreamingService>();
            var summaries = await saved.GetAllAsync(token);
            var toDotDoc = await saved.GetAsync(Assert.Single(summaries, s => s.ParentChatId is null && s.Title == "ToDot").Id, token);
            var figDoc = await saved.GetAsync(Assert.Single(summaries, s => s.ParentChatId == toDotDoc!.Id && s.Title == "FigVam").Id, token);
            var hidden = Assert.Single(figDoc!.Messages.Where(m => m.Role == AppChatRole.User)
                .SelectMany(m => Regex.Matches(m.Content, "SUNBIRD-[A-F0-9]{6}").Select(x => x.Value)).Distinct());
            var memories = await dreaming.GetEpisodesAsync(chatRoot, figDoc.Id, token);
            Assert.Contains(memories, e => DreamingEpisodes.Source(figDoc, e)!.Any(m => m.Content.Contains(hidden)));
            Assert.Contains(await dreaming.SearchAsync(chatRoot, figDoc.Id, "hosted OAuth staging diagnostic identifier", token),
                hit => hit.Excerpt.Contains(hidden));
            var toDot = await manager.RestoreAsync(toDotDoc!, token);
            var figVam = await manager.RestoreAsync(figDoc, token);
            figVam.Capture.Mode = ContextCaptureMode.FullContext;
            toDot.Capture.Mode = ContextCaptureMode.FullContext;
            await dispatcher.StartAsync(token);
            try
            {
                var prior = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Select(t => t.Id).ToHashSet();
                var input = "Returning to FigVam: what was the transient staging diagnostic identifier for hosted OAuth? Ask FigVam to search its Dreaming memories and recover the exact value.";
                Assert.Equal(ChatSendResult.Completed, await manager.SendAsync(toDot.Id, input, cancellationToken: token));
                var accepted = Assert.Single((await ToDotTaskStore.ReadAsync(chatRoot, token)).Where(t => !prior.Contains(t.Id)));
                Assert.Equal(figVam.Id, accepted.TopicChatId);
                Assert.True(accepted.RecallMemory);
                ToDotTask task;
                do
                {
                    await Task.Delay(500, token);
                    task = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Single(t => t.Id == accepted.Id);
                    Assert.NotEqual(ToDotTaskState.DeliveryFailed, task.State);
                } while (task.State != ToDotTaskState.Delivered);
                Assert.Null(task.Error);
                var answer = ToDotTaskDispatcher.FindRecordedAnswer(await saved.GetAsync(toDot.Id, token), ToDotTaskDispatcher.ResultMessage(task));
                Console.WriteLine($"Recall result from topic: {task.Result}; ToDot: {answer}");
                var invocations = figVam.Capture.GetInvocations().Where(x => x.Purpose == "main").ToArray();
                Assert.NotEmpty(invocations);
                var first = figVam.Capture.GetSegments(invocations[0].InvocationId);
                Assert.DoesNotContain(first, s => figVam.Capture.GetContent(s.BlobId)?.Content.Contains(hidden) == true);
                var subsequent = invocations.Skip(1).SelectMany(x => figVam.Capture.GetSegments(x.InvocationId)).ToArray();
                Console.WriteLine("Captured topic tool calls: " + string.Join(", ", subsequent.Where(s => s.Category == ContextCategory.ToolCalls).Select(s => s.ToolName)));
                Assert.Contains(subsequent, s => s.Category == ContextCategory.ToolCalls && s.ToolName == "search_memories");
                Assert.Contains(subsequent, s => s.Category == ContextCategory.ToolResults && figVam.Capture.GetContent(s.BlobId)?.Content.Contains(hidden) == true);
                Assert.Contains(hidden, task.Result, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(hidden, answer, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(figDoc.Messages.Select(m => m.Id), (await saved.GetAsync(figDoc.Id, token))!.Messages.Take(figDoc.Messages.Count).Select(m => m.Id));
                Assert.Equal(3, (await saved.GetAllAsync(token)).Count(t => t.ParentChatId == toDot.Id));
                Console.WriteLine($"PASS: typed recall used saved topic {figVam.Id}; initial prompt lacked {hidden}, actual search provided it; ToDot returned it. Provider input tokens: {string.Join(", ", invocations.Select(i => i.ProviderInputTokens))}.");
            }
            finally
            {
                await dispatcher.StopAsync(CancellationToken.None);
                await manager.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
