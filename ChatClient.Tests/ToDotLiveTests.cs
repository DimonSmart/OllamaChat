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
                Id = serverId,
                Name = "ToDot live test",
                BaseUrl = url!,
                ServerType = ServerType.ChatGpt,
                ApiKey = "local-test"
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
                Configuration = new AppChatConfiguration(model!, []),
                Agents = [],
                RuntimeReference = resolved.RuntimeReference,
                RuntimeDefaultModel = resolved.DefaultModel,
                RuntimeParticipant = resolved.PresentationParticipant,
                RuntimeInputs = resolved.Inputs,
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
                while (toDot.IsBusy)
                    await Task.Delay(250, token);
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
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ToDotDelegatesRepositoryCloneToASavedCodingTemplate()
    {
        var url = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_URL");
        var model = Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_TEST_MODEL");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("OLLAMACHAT_TODOT_DOCKER_TEST") == "1" &&
            !string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(model),
            "Opt in with OLLAMACHAT_TODOT_DOCKER_TEST=1, a real Docker installation and local tool-capable model URL/name.");
        var root = Directory.CreateTempSubdirectory("todot-coding-live-");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(8));
        var token = timeout.Token;
        try
        {
            var chatRoot = Path.Combine(root.FullName, "Chats");
            var workspaceRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "Workspaces")).FullName;
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(workspaceRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
            var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ChatClient.Api"));
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = source, EnvironmentName = "Development" });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:RootPath"] = root.FullName, ["AgentFileMemory:RootPath"] = Path.Combine(root.FullName, "Memory") });
            builder.Services.AddApplicationServices(builder.Configuration, builder.Environment);
            await using var app = builder.Build();
            await using var scope = app.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await services.GetRequiredService<AgentTemplateSeeder>().SeedAsync();
            await services.GetRequiredService<CompactionProfileSeeder>().SeedAsync();
            await services.GetRequiredService<SandboxProfileSeeder>().SeedAsync();
            var serverId = Guid.NewGuid();
            await services.GetRequiredService<ILlmServerConfigService>().CreateAsync(new LlmServerConfig
            { Id = serverId, Name = "ToDot coding live test", BaseUrl = url!, ServerType = ServerType.ChatGpt, ApiKey = "local-test" });
            await services.GetRequiredService<IModelRuntimeLimitsRepository>().SaveAllAsync([
                new ModelRuntimeLimits { ServerId = serverId, ModelName = model!, ContextWindowTokens = 8192, MaxOutputTokens = 1024 }
            ], token);
            var sandbox = Assert.Single(await services.GetRequiredService<ISandboxProfileService>().GetAllAsync());
            var workspace = await services.GetRequiredService<IWorkspaceService>().CreateAsync(new WorkspaceDefinition
            { Name = "Isolated live test workspace", Path = workspaceRoot }, token);
            var coder = new AgentTemplateDefinition
            {
                AgentName = "Coding test agent",
                Summary = "Clone public repositories and inspect source using the Docker shell.",
                Content = "You must inspect the real repository using the run_shell tool in the sandbox. Report only verified file contents. Never push changes.",
                EnableShell = true,
                DefaultSandboxProfileId = sandbox.Id
            };
            await services.GetRequiredService<IAgentTemplateService>().CreateAsync(coder);
            await services.GetRequiredService<IUserSettingsService>().SaveSettingsAsync(new UserSettings
            {
                DefaultModel = new ServerModelSelection(serverId, model),
                SavedChats = new SavedChatsSettings { AutoSaveEnabled = true, StorageRoot = chatRoot },
                ToDotRouting = new ToDotRoutingSettings { AgentTemplateIds = [coder.Id], WorkspaceId = workspace.Id }
            }, token);
            var resolver = services.GetRequiredService<IAgentSessionDefinitionResolver>();
            var resolved = await resolver.ResolveAsync(new AgentDefinitionReference(AgentDefinitionKind.SavedAgent, ToDotAgentDefinitions.ToDotId.ToString("D")),
                new AgentSessionDefinitionRequest { UiModelSelection = new ServerModelSelection(serverId, model), UseCompleteModelSelection = true }, token);
            Assert.True(resolved.Validation.CanLaunch);
            var manager = services.GetRequiredService<ChatManager>();
            var dispatcher = services.GetRequiredService<ToDotTaskDispatcher>();
            var saved = services.GetRequiredService<ISavedChatService>();
            var parent = await manager.CreateAsync(new ChatEngineSessionStartRequest
            {
                Configuration = new AppChatConfiguration(model!, []),
                Agents = [],
                RuntimeReference = resolved.RuntimeReference,
                RuntimeDefaultModel = resolved.DefaultModel,
                RuntimeParticipant = resolved.PresentationParticipant
            }, token);
            await dispatcher.StartAsync(token);
            try
            {
                await manager.SendAsync(parent.Id, "Repository for this project: https://github.com/DimonSmart/DslKit.git. Reply directly acknowledging the URL.", cancellationToken: token);
                await manager.SendAsync(parent.Id, "Delegate to the configured coding test agent in a new topic: clone the repository we just identified with git clone --depth 1 into repo, read its real README.md first heading and report it verbatim. Include the exact repository URL from the preceding message in the request.", cancellationToken: token);
                var tasks = await ToDotTaskStore.ReadAsync(chatRoot, token);
                var task = tasks.Last();
                Assert.Contains("github.com/DimonSmart/DslKit", task.Request, StringComparison.OrdinalIgnoreCase);
                // Approvals are never bypassed in product code. This opt-in experiment approves only its own isolated clone commands.
                while (true)
                {
                    var current = (await ToDotTaskStore.ReadAsync(chatRoot, token)).Single(t => t.Id == task.Id);
                    Assert.NotEqual(ToDotTaskState.DeliveryFailed, current.State);
                    if (current.State == ToDotTaskState.Delivered)
                    {
                        Assert.Null(current.Error);
                        Assert.Contains("small languages, native C#", current.Result!, StringComparison.OrdinalIgnoreCase);
                        break;
                    }
                    if (manager.GetSession(task.TopicChatId)?.Runtime is { PendingToolApproval: { } approval } runtime)
                    {
                        Assert.Equal(ChatClient.Application.Services.Sandbox.SandboxToolNames.RunShell, approval.ToolName);
                        await runtime.RespondToToolApprovalAsync(ToolApprovalDecision.ApproveForSession, token);
                    }
                    await Task.Delay(250, token);
                }
                var document = (await saved.GetAsync(task.TopicChatId, token))!;
                Assert.Equal(coder.Id, Guid.Parse(document.Launch.RuntimeReference!.Id));
                Assert.True(document.Launch.Overrides.IsToDotTopic);
                var checkout = Path.Combine(document.Launch.Overrides.WorkspacePath!, "repo");
                Assert.True(Directory.Exists(Path.Combine(checkout, ".git")));
                Assert.StartsWith("# DslKit", await File.ReadAllTextAsync(Path.Combine(checkout, "README.md"), token));
            }
            finally { await dispatcher.StopAsync(CancellationToken.None); await manager.StopAsync(CancellationToken.None); }
        }
        finally { root.Delete(true); }
    }

}
