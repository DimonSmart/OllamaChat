using ChatClient.Api;
using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Api.Services;
using ChatClient.Api.Services.ToDot;
using ChatClient.Api.Services.Seed;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Application.Services.Agentic;
using ChatClient.Application.Services.AgentRuntime;
using ChatClient.Domain.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ChatClient.Tests;

/// <summary>Opt-in experiment using the actual OllamaChat runtime, MCP, saved chats and a local OpenAI-compatible model.</summary>
public sealed class ToDotLiveTests
{
    [Fact]
    public async Task ToDotRoutesTwoTopicsAndRecallsAfterReopening()
    {
        var url = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_URL");
        var model = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_MODEL");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(model),
            "Set OLLAMACHAT_TODOT_TEST_URL and OLLAMACHAT_TODOT_TEST_MODEL to run with a local model.");
        var root = Path.Combine(Path.GetTempPath(), "toDot-live-" + Guid.NewGuid().ToString("N"));
        var chatRoot = Path.Combine(root, "Chats");
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ChatClient.Api"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(8));
        var token = timeout.Token;
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = source, EnvironmentName = "Development" });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:RootPath"] = root });
            builder.Services.AddApplicationServices(builder.Configuration, builder.Environment);
            await using var app = builder.Build();
            await using var scope = app.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await services.GetRequiredService<AgentTemplateSeeder>().SeedAsync();
            await services.GetRequiredService<CompactionProfileSeeder>().SeedAsync();
            var serverId = Guid.NewGuid();
            await services.GetRequiredService<ILlmServerConfigService>().CreateAsync(new LlmServerConfig
            {
                Id = serverId, Name = "ToDot live test", BaseUrl = url!, ServerType = ServerType.ChatGpt, ApiKey = "local-test"
            });
            await services.GetRequiredService<IModelRuntimeLimitsRepository>().SaveAllAsync([
                new ModelRuntimeLimits { ServerId = serverId, ModelName = model!, ContextWindowTokens = 8192, MaxOutputTokens = 1024 }
            ], token);
            var settings = services.GetRequiredService<IUserSettingsService>();
            await settings.SaveSettingsAsync(new UserSettings
            {
                DefaultModel = new ServerModelSelection(serverId, model),
                SavedChats = new SavedChatsSettings { AutoSaveEnabled = true, StorageRoot = chatRoot }
            }, token);
            var resolver = services.GetRequiredService<IAgentSessionDefinitionResolver>();
            var resolved = await resolver.ResolveAsync(new AgentDefinitionReference(AgentDefinitionKind.SavedAgent, ToDotAgentDefinitions.ToDotId.ToString("D")),
                new AgentSessionDefinitionRequest { UiModelSelection = new ServerModelSelection(serverId, model), UseCompleteModelSelection = true }, token);
            Assert.True(resolved.Validation.CanLaunch, string.Join("; ", resolved.Validation.Problems.Select(p => p.Message)));
            var manager = services.GetRequiredService<ChatManager>();
            var dispatcher = services.GetRequiredService<ToDotTaskDispatcher>();
            var saved = services.GetRequiredService<ISavedChatService>();
            var toDot = await manager.CreateAsync(new ChatEngineSessionStartRequest
            {
                Configuration = new AppChatConfiguration(model!, []), Agents = [],
                RuntimeReference = resolved.RuntimeReference, RuntimeDefaultModel = resolved.DefaultModel,
                RuntimeParticipant = resolved.PresentationParticipant, RuntimeInputs = resolved.Inputs,
                LaunchBehavior = resolved.Descriptor.LaunchBehavior
            }, token);
            await dispatcher.StartAsync(token);
            try
            {
                await Send("For project Cedar, remember the deployment color is COBALT-37. Delegate this to topic Cedar and ask it to store the fact in file memory.");
                await Send("For project Nimbus, remember the release label is ORCHID-52. Delegate this to topic Nimbus and ask it to store the fact in file memory.");
                var topics = (await saved.GetAllAsync(token)).Where(t => t.ParentChatId == toDot.Id).ToArray();
                Assert.Equal(2, topics.Length);
                var cedarId = Assert.Single(topics, x => x.Title.Equals("Cedar", StringComparison.OrdinalIgnoreCase)).Id;
                await manager.CloseAsync(cedarId);
                var rootDocument = await saved.GetAsync(toDot.Id, token);
                await manager.CloseAsync(toDot.Id);
                toDot = await manager.RestoreAsync(rootDocument!, token);
                var recalled = await Send("Returning to project Cedar. What deployment color did I ask you to remember? Delegate to the existing Cedar topic.");
                Assert.Contains("COBALT-37", recalled, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(2, (await saved.GetAllAsync(token)).Count(t => t.ParentChatId == toDot.Id));
                var topicDocument = await saved.GetAsync(cedarId, token);
                Console.WriteLine($"Cedar persisted messages: {topicDocument!.Messages.Count}");
                var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(p => Path.GetExtension(p).Equals(".md", StringComparison.OrdinalIgnoreCase)).ToArray();
                Console.WriteLine($"Memory files: {string.Join(", ", files.Select(Path.GetFileName))}");
                var chapters = files.Where(p => !Path.GetFileName(p).EndsWith("_description.md", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(p).Equals("memories.md", StringComparison.OrdinalIgnoreCase)).ToArray();
                Assert.Contains(chapters, p => File.ReadAllText(p).Contains("COBALT-37", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(chapters, p => File.ReadAllText(p).Contains("ORCHID-52", StringComparison.OrdinalIgnoreCase));
                Console.WriteLine($"Root tokens on model turns: {string.Join(", ", toDot.Runtime.Messages.Where(m => m.Usage is not null).Select(m => m.Usage!.InputTokens))}");
            }
            finally
            {
                await dispatcher.StopAsync(CancellationToken.None);
                await manager.StopAsync(CancellationToken.None);
            }

            async Task<string> Send(string input)
            {
                var old = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Select(t => t.Id).ToHashSet();
                while (toDot.IsBusy) await Task.Delay(250, token);
                Assert.Equal(ChatSendResult.Completed, await manager.SendAsync(toDot.Id, input, cancellationToken: token));
                var accepted = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Where(t => !old.Contains(t.Id)).ToArray();
                Assert.Single(accepted);
                Assert.Contains(toDot.Runtime.Messages, m => m.Role == AppChatRole.Assistant &&
                    m.Content.Contains($"Queued: {accepted[0].Topic}. The result will appear here.", StringComparison.Ordinal));
                var id = accepted[0].Id;
                while (true)
                {
                    var current = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Single(t => t.Id == id);
                    Assert.NotEqual(ToDotTaskState.DeliveryFailed, current.State);
                    if (current.State == ToDotTaskState.Delivered)
                    {
                        Assert.Null(current.Error);
                        var answer = ToDotTaskDispatcher.FindRecordedAnswer(await saved.GetAsync(toDot.Id, token),
                            ToDotTaskDispatcher.ResultMessage(current));
                        Assert.False(string.IsNullOrWhiteSpace(answer));
                        Console.WriteLine($"{current.Topic}: {current.Result}");
                        Console.WriteLine($"ToDot response: {answer}");
                        if (input.StartsWith("Returning", StringComparison.Ordinal))
                            Assert.Contains("COBALT-37", answer!, StringComparison.OrdinalIgnoreCase);
                        return current.Result ?? "";
                    }
                    await Task.Delay(500, token);
                }
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
