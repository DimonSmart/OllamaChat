using ChatClient.Api.Services.BuiltIn;
using ChatClient.Api.Services.ToDot;
using ChatClient.Domain.Models;
using System.Text.Json;

namespace ChatClient.Tests;

public sealed class ToDotStorageCompatibilityTests
{
    [Fact]
    public void OnlyRenamedToDotToolsAreMappedWithoutBroadeningSelection()
    {
        var binding = new McpServerSessionBinding
        {
            ServerName = "Built-in Dot",
            Enabled = true,
            SelectAllTools = false,
            SelectedTools = ["report_to_dot"]
        };
        var normalized = binding.Clone();
        Assert.Equal(ToDotAgentDefinitions.McpServerId, normalized.ServerId);
        Assert.Equal("Built-in ToDot", normalized.ServerName);
        Assert.True(binding.Matches(BuiltInToDotMcpServerTools.Descriptor));
        Assert.False(normalized.SelectAllTools);
        Assert.Equal("report_to_todot", Assert.Single(normalized.SelectedTools));

        var unrelated = new McpServerSessionBinding
        {
            ServerId = Guid.NewGuid(),
            ServerName = "Built-in Dot",
            SelectAllTools = false,
            SelectedTools = ["report_to_dot"]
        };
        Assert.False(unrelated.IsToDotServer);
        Assert.Equal("report_to_dot", Assert.Single(unrelated.Clone().SelectedTools));
    }

    [Fact]
    public async Task InvalidRecordDoesNotBlockHealthyTaskOrRemoveTheOriginal()
    {
        var root = Directory.CreateTempSubdirectory("todot-corrupt-task-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var task = new ToDotTask(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Topic", "Request", DateTimeOffset.UtcNow);
            await ToDotTaskStore.SaveAsync(root.FullName, task, token);
            var paths = new[] { Path.Combine(root.FullName, ".dot-tasks", "truncated.json"), Path.Combine(root.FullName, ".dot-tasks", "incomplete.json") };
            await File.WriteAllTextAsync(paths[0], "{", token);
            await File.WriteAllTextAsync(paths[1], "{}", token);
            var invalid = new List<string>();
            Assert.Equal(task, Assert.Single(await ToDotTaskStore.ReadAsync(root.FullName, token, onInvalidRecord: (path, _) => invalid.Add(path))));
            Assert.Equal(paths.Order(), invalid.Order());
            Assert.All(paths, path => Assert.True(File.Exists(path)));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task OldDurableTaskCanBeRecoveredAndDeliveredWithoutChangingItsIdentity()
    {
        var root = Directory.CreateTempSubdirectory("todot-format-").FullName;
        var token = TestContext.Current.CancellationToken;
        try
        {
            var directory = Path.Combine(root, ".dot-tasks");
            Directory.CreateDirectory(directory);
            var id = Guid.NewGuid();
            var coordinator = Guid.NewGuid();
            var topic = Guid.NewGuid();
            var json = JsonSerializer.Serialize(new
            {
                Id = id,
                DotChatId = coordinator,
                TopicChatId = topic,
                Topic = "FigVam",
                Request = "Set cover",
                Created = DateTimeOffset.UtcNow,
                State = ToDotTaskState.Delivering,
                Result = "Cover set"
            });
            await File.WriteAllTextAsync(Path.Combine(directory, $"{id:N}.json"), json, token);

            var task = Assert.Single(await ToDotTaskStore.ReadAsync(root, token));
            Assert.Equal(coordinator, task.ToDotChatId);
            var input = ToDotTaskDispatcher.ResultMessage(task);
            Assert.StartsWith("[ToDot task result ", input.ModelText);
            var actualLegacyText = $"[Dot task result {id:D}] Topic: FigVam\nDelegated request: Set cover\nResult:\nCover set";
            var fake = new AppChatMessage(actualLegacyText, DateTime.UtcNow, AppChatRole.User);
            var answer = new AppChatMessage("Done", DateTime.UtcNow, AppChatRole.Assistant);
            var actual = new AppChatMessage(actualLegacyText, DateTime.UtcNow, AppChatRole.User, agentId: $"chat:{topic:D}");
            Assert.Null(ToDotTaskDispatcher.FindRecordedAnswer(new SavedChatDocument { Messages = [fake, answer] }, input));
            Assert.Equal("Done", ToDotTaskDispatcher.FindRecordedAnswer(new SavedChatDocument { Messages = [actual, answer] }, input));
            await ToDotTaskStore.SaveAsync(root, task with { State = ToDotTaskState.Delivered }, token);
            var delivered = Assert.Single(await ToDotTaskStore.ReadAsync(root, token));
            Assert.Equal(task.Id, delivered.Id);
            Assert.Equal(coordinator, delivered.ToDotChatId);
            Assert.Equal(ToDotTaskState.Delivered, delivered.State);
            Assert.Empty(await ToDotTaskStore.ReadAsync(root, token, includeDelivered: false));
        }
        finally { Directory.Delete(root, true); }
    }
}
