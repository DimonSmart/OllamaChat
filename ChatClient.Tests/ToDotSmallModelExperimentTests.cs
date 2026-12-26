using System.Diagnostics;
using System.Text.Json;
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

/// <summary>Opt-in end-to-end native runtime evaluation. All prompts and test facts are synthetic.</summary>
public sealed class ToDotSmallModelExperimentTests
{
    [Fact]
    public async Task SimpleInterleavedTopicsWithRealModel()
    {
        var url = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_URL");
        var model = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_MODEL");
        var trace = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_EVAL_TRACE");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(model)
            && !string.IsNullOrWhiteSpace(trace), "Set local model URL, model and eval trace path.");
        var routingOnly = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_EVAL_SCENARIO") == "routing";
        var firstAlpha = routingOnly ? "For Project Alpha reply ALPHA-17." : "Project Alpha: remember my color is BLUE-47 in this topic's memory. Acknowledge my color.";
        var firstBeta = routingOnly ? "For Project Beta reply BETA-62." : "Project Beta: remember my number is 73 in this topic's memory. Acknowledge my number.";
        var returnAlpha = routingOnly ? "Back to Project Alpha, reply ALPHA-18." : "Back to Project Alpha. What color did I ask you to remember?";
        var alphaExpected = routingOnly ? "ALPHA-17" : "BLUE-47";
        var betaExpected = routingOnly ? "BETA-62" : "73";
        var returnExpected = routingOnly ? "ALPHA-18" : "BLUE-47";
        var fanout = routingOnly ? "Two tasks: Project Alpha reply ALPHA-OK; Project Beta reply BETA-OK." : "Two separate tasks: Project Alpha should reply ALPHA-OK. Project Beta should reply BETA-OK. Please ask each topic separately.";
        var root = Path.Combine(Path.GetTempPath(), "todot-small-eval-" + Guid.NewGuid().ToString("N"));
        var chatRoot = Path.Combine(root, "Chats");
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ChatClient.Api"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(18));
        var token = timeout.Token;
        var stopwatch = Stopwatch.StartNew();
        var rows = new List<object>();
        var failures = new List<string>();
        var json = new JsonSerializerOptions { WriteIndented = false };

        void Record(string kind, object data)
        {
            var row = new { timeSeconds = stopwatch.Elapsed.TotalSeconds, kind, data };
            rows.Add(row);
            File.AppendAllText(trace!, JsonSerializer.Serialize(row, json) + "\n");
            Console.WriteLine(JsonSerializer.Serialize(row, json));
        }

        void Check(string name, bool pass, object evidence)
        {
            Record("check", new { name, pass, evidence });
            if (!pass)
                failures.Add(name);
        }

        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = source,
                EnvironmentName = "Development"
            });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:RootPath"] = root,
                ["AgentFileMemory:RootPath"] = Path.Combine(root, "Memory")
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
                Name = "ToDot small model eval",
                BaseUrl = url!,
                ServerType = ServerType.ChatGpt,
                ApiKey = "local-test"
            });
            await services.GetRequiredService<IModelRuntimeLimitsRepository>().SaveAllAsync([
                new ModelRuntimeLimits { ServerId = serverId, ModelName = model!, ContextWindowTokens = 8192, MaxOutputTokens = 256 }
            ], token);
            await services.GetRequiredService<IUserSettingsService>().SaveSettingsAsync(new UserSettings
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
                Configuration = new AppChatConfiguration(model!, []),
                Agents = [],
                RuntimeReference = resolved.RuntimeReference,
                RuntimeDefaultModel = resolved.DefaultModel,
                RuntimeParticipant = resolved.PresentationParticipant,
                RuntimeInputs = resolved.Inputs,
                LaunchBehavior = resolved.Descriptor.LaunchBehavior
            }, token);
            Record("start", new { model, scenario = routingOnly ? "routing-only" : "memory", toDot = toDot.Id, runtime = "native ChatManager + ToDotTaskDispatcher" });
            await dispatcher.StartAsync(token);
            try
            {
                var greet = await Send("Hello.", 0);
                var greeting = (await saved.GetAsync(toDot.Id, token))?.Messages.LastOrDefault(m => m.Role == AppChatRole.Assistant)?.Content;
                Check("greeting/direct", greet.Length == 0 && (Has(greeting, "hello") || Has(greeting, "hi") || Has(greeting, "welcome")) &&
                    !Has(greeting, "Cedar") && !Has(greeting, "queued") && !Has(greeting, "<think>") && !Has(greeting, "</think>") &&
                    !Has(greeting, "answer_direct"), new { greeting });

                var alpha = await Send(firstAlpha, 1);
                var a = alpha.SingleOrDefault(t => IsTopic(t, "Alpha"));
                Check("alpha own topic", a is not null && a.Error is null && Has(a.Result, alphaExpected),
                    alpha.Select(Summary));

                var beta = await Send(firstBeta, 1);
                var b = beta.SingleOrDefault(t => IsTopic(t, "Beta"));
                Check("beta own topic", b is not null && b.Error is null && Has(b.Result, betaExpected),
                    beta.Select(Summary));
                Check("distinct child identities", a is not null && b is not null && a.TopicChatId != b.TopicChatId,
                    new { alpha = a?.TopicChatId, beta = b?.TopicChatId });

                if (a is not null)
                {
                    await manager.CloseAsync(a.TopicChatId);
                    var rootDocument = await saved.GetAsync(toDot.Id, token);
                    await manager.CloseAsync(toDot.Id);
                    toDot = await manager.RestoreAsync(rootDocument!, token);
                    Record("restored", new { rootId = toDot.Id, alphaId = a.TopicChatId });
                }

                var recall = await Send(returnAlpha, 1);
                var ra = recall.SingleOrDefault(t => IsTopic(t, "Alpha"));
                Check("alpha reuse after close/root restore", a is not null && ra is not null &&
                    ra.TopicChatId == a.TopicChatId && ra.Error is null && Has(ra.Result, returnExpected),
                    recall.Select(Summary));

                var two = await Send(fanout, 2);
                var ta = two.SingleOrDefault(t => IsTopic(t, "Alpha"));
                var tb = two.SingleOrDefault(t => IsTopic(t, "Beta"));
                Check("two requests in one message", two.Length == 2 && ta is not null && tb is not null,
                    two.Select(Summary));
                Check("independent output and reused ids", a is not null && b is not null && ta?.TopicChatId == a.TopicChatId &&
                    tb?.TopicChatId == b.TopicChatId && Has(ta.Result, "ALPHA-OK") && !Has(ta.Result, "BETA-OK") &&
                    Has(tb.Result, "BETA-OK") && !Has(tb.Result, "ALPHA-OK"), two.Select(Summary));

                var children = (await saved.GetAllAsync(token)).Where(t => t.ParentChatId == toDot.Id).ToArray();
                Check("no duplicate topic identities", children.Length == 2, children.Select(c => new { c.Id, c.Title }));
                var tasks = await ToDotTaskStore.ReadAsync(chatRoot, token);
                var document = await saved.GetAsync(toDot.Id, token);
                var resultCounts = tasks.Select(t => new
                {
                    t.Id,
                    count = document?.Messages.Count(m =>
                    m.ToDotDelivery?.TaskId == t.Id && m.ToDotDelivery.Kind != ToDotDeliveryKind.Request) ?? 0
                }).ToArray();
                Check("each accepted task delivers exactly once", resultCounts.Length > 0 && resultCounts.All(t => t.count == 1), resultCounts);
                Record("final", new { failures, children = children.Select(c => new { c.Id, c.Title }), tasks = tasks.Select(Summary) });
            }
            finally
            {
                await dispatcher.StopAsync(CancellationToken.None);
                await manager.StopAsync(CancellationToken.None);
            }

            async Task<ToDotTask[]> Send(string prompt, int expected)
            {
                var old = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Select(t => t.Id).ToHashSet();
                while (toDot.IsBusy)
                    await Task.Delay(250, token);
                Record("prompt", new { prompt, expected });
                var result = await manager.SendAsync(toDot.Id, prompt, cancellationToken: token);
                var accepted = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Where(t => !old.Contains(t.Id)).ToArray();
                var rootAfter = await saved.GetAsync(toDot.Id, token);
                Record("accepted", new
                {
                    sendResult = result.ToString(),
                    tasks = accepted.Select(Summary),
                    rootMessages = rootAfter?.Messages.TakeLast(4).Select(m => new { role = m.Role.ToString(), m.Content, m.ToolInvocations })
                });
                Check("accepted count: " + prompt, accepted.Length == expected && result == ChatSendResult.Completed,
                    accepted.Select(Summary));
                if (accepted.Length == 0)
                {
                    var direct = await saved.GetAsync(toDot.Id, token);
                    Record("direct", new { answer = direct?.Messages.LastOrDefault(m => m.Role == AppChatRole.Assistant)?.Content });
                    return [];
                }
                var wait = Stopwatch.StartNew();
                while (true)
                {
                    var current = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Where(t => !old.Contains(t.Id)).ToArray();
                    if (current.All(t => t.State is ToDotTaskState.Delivered or ToDotTaskState.DeliveryFailed))
                    {
                        var doc = await saved.GetAsync(toDot.Id, token);
                        foreach (var task in current)
                        {
                            var response = ToDotTaskDispatcher.FindRecordedAnswer(doc, ToDotTaskDispatcher.ResultMessage(task));
                            var child = await saved.GetAsync(task.TopicChatId, token);
                            Record("delivered", new
                            {
                                task = Summary(task),
                                rootAnswer = response,
                                childMessages = child?.Messages.Count,
                                childTools = child?.Messages.SelectMany(m => m.ToolInvocations).ToArray()
                            });
                            Check("delivery: " + task.Topic, task.State == ToDotTaskState.Delivered && task.Error is null &&
                                !string.IsNullOrWhiteSpace(response), Summary(task));
                        }
                        return current;
                    }
                    if (wait.Elapsed > TimeSpan.FromMinutes(5))
                    {
                        Record("wait timeout", current.Select(Summary));
                        failures.Add("delivery timeout");
                        return current;
                    }
                    await Task.Delay(500, token);
                }
            }

        }
        catch (Exception ex)
        {
            Record("exception", new { exception = ex.ToString(), failures });
            throw;
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
        Assert.True(failures.Count == 0, string.Join("; ", failures));

        static bool IsTopic(ToDotTask t, string title) => t.Topic.Contains(title, StringComparison.OrdinalIgnoreCase);
        static bool Has(string? value, string needle) => value?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;
        static object Summary(ToDotTask t) => new
        {
            t.Id,
            t.TopicChatId,
            t.Topic,
            t.Request,
            state = t.State.ToString(),
            t.Result,
            t.Error,
            t.RunId,
            t.DeliveryRunId,
            t.OriginalMessageId
        };
    }
}
