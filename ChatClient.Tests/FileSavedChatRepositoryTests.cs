using ChatClient.Domain.Models;
using ChatClient.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ChatClient.Tests;

public sealed class FileSavedChatRepositoryTests
{
    [Fact]
    public async Task SaveAndGetAllAsync_RoundTripsAgentNameAndRuntimeReferenceAndUsesCamelCaseMetadata()
    {
        var root = CreateRoot();
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            await repository.SaveAsync(root, chat, TestContext.Current.CancellationToken);

            var summary = Assert.Single(await repository.GetAllAsync(root, TestContext.Current.CancellationToken));
            Assert.Equal(chat.Launch.RuntimeReference, summary.RuntimeReference);
            Assert.Equal(chat.Launch.AgentName, summary.AgentName);
            Assert.Equal(chat.ParentChatId, summary.ParentChatId);
            var json = await File.ReadAllTextAsync(Path.Combine(root, $"{chat.Id:N}.json"), TestContext.Current.CancellationToken);
            Assert.Contains("\"parentChatId\"", json, StringComparison.Ordinal);
            Assert.Contains("\"runtimeReference\"", json, StringComparison.Ordinal);
            Assert.Contains("\"agentName\"", json, StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SavedChatSummaryUsesActualLaunchWorkspaceAndSupportsOldChatsWithoutPath()
    {
        var root = CreateRoot();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            chat.Launch.Overrides.WorkspacePath = Path.Combine(root, "resolved-workspace");
            await repository.SaveAsync(root, chat, token);
            // Both the freshly written cached summary and the on-disk summary
            // used after restarting the application contain the assigned path.
            Assert.Equal(chat.Launch.Overrides.WorkspacePath, Assert.Single(await repository.GetAllAsync(root, token)).WorkspacePath);
            var fresh = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            Assert.Equal(chat.Launch.Overrides.WorkspacePath, Assert.Single(await fresh.GetAllAsync(root, token)).WorkspacePath);

            var documentPath = Path.Combine(root, $"{chat.Id:N}.json");
            var document = JsonNode.Parse(await File.ReadAllTextAsync(documentPath, token))!.AsObject();
            Assert.True(document["launch"]!["overrides"]!.AsObject().Remove("workspacePath"));
            await File.WriteAllTextAsync(documentPath, document.ToJsonString(), token);
            fresh = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            Assert.Null(Assert.Single(await fresh.GetAllAsync(root, token)).WorkspacePath);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SaveAndGetAsync_RoundTripsWorkflowMessageFieldsWithoutCopyingContentToStatistics()
    {
        var root = CreateRoot();
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var message = new AppChatMessage(
                "Workflow response",
                DateTime.UtcNow,
                AppChatRole.Assistant,
                statistics: "technical metadata",
                agentId: "writer",
                agentName: "Writer",
                usage: new ChatRunUsage(10, 20, 30, 2, TimeSpan.FromSeconds(3)));
            var chat = CreateChat();
            chat.Messages = [message];

            await repository.SaveAsync(root, chat, TestContext.Current.CancellationToken);
            var restored = await repository.GetAsync(root, chat.Id, TestContext.Current.CancellationToken);

            Assert.NotNull(restored);
            var restoredMessage = Assert.Single(restored.Messages);
            Assert.Equal(message.Content, restoredMessage.Content);
            Assert.Equal(message.Statistics, restoredMessage.Statistics);
            Assert.Equal(message.AgentId, restoredMessage.AgentId);
            Assert.Equal(message.AgentName, restoredMessage.AgentName);
            Assert.Equal(message.Usage, restoredMessage.Usage);
            Assert.NotEqual(restoredMessage.Content, restoredMessage.Statistics);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task GetAsync_LegacyDocumentWithoutParentChatIdLoadsAsRoot()
    {
        var root = CreateRoot();
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            chat.ParentChatId = null;
            await repository.SaveAsync(root, chat, TestContext.Current.CancellationToken);

            var path = Path.Combine(root, $"{chat.Id:N}.json");
            var document = JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!.AsObject();
            Assert.True(document.Remove("parentChatId"));
            await File.WriteAllTextAsync(path, document.ToJsonString(), TestContext.Current.CancellationToken);

            var restored = await repository.GetAsync(root, chat.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(restored);
            Assert.Null(restored.ParentChatId);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LegacyCoordinatorPresentationChangesWithoutChangingNativeSnapshotOrHistory()
    {
        var root = CreateRoot();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            chat.Title = "Dot";
            chat.Launch.AgentName = "Dot";
            chat.Launch.RuntimeReference = new SavedChatRuntimeReference("SavedAgent", ToDotAgentDefinitions.ToDotId.ToString("D"));
            chat.NativeSession = new SavedChatNativeSession { SnapshotJson = "unchanged native data" };
            chat.Messages.Add(new AppChatMessage("I was called Dot then.", DateTime.Now, AppChatRole.Assistant));
            await repository.SaveAsync(root, chat, token);
            var summary = Assert.Single(await repository.GetAllAsync(root, token));
            Assert.Equal("ToDot", summary.Title);
            Assert.Equal("ToDot", summary.AgentName);
            var freshRepository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            Assert.Equal("ToDot", Assert.Single(await freshRepository.GetAllAsync(root, token)).Title);
            var restored = (await freshRepository.GetAsync(root, chat.Id, token))!;
            Assert.Equal("ToDot", restored.Title);
            Assert.Equal("ToDot", restored.Launch.AgentName);
            Assert.Equal(chat.Id, restored.Id);
            Assert.Equal(chat.Launch.RuntimeReference, restored.Launch.RuntimeReference);
            Assert.Equal("unchanged native data", restored.NativeSession!.SnapshotJson);
            Assert.Equal("I was called Dot then.", Assert.Single(restored.Messages).Content);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LegacyChatMetadataEditDoesNotResetActivityAndCatalogPreservesNewCheckpoint()
    {
        var root = CreateRoot();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            var originalActivity = chat.UpdatedAtUtc;
            Assert.Null(chat.LastActivityAtUtc);
            await repository.SaveAsync(root, chat, token);
            await repository.UpdateAsync(root, chat.Id, current =>
            {
                current.Title = "Renamed";
                current.UpdatedAtUtc = originalActivity.AddHours(1);
                return current;
            }, token);
            var afterRename = (await repository.GetAsync(root, chat.Id, token))!;
            Assert.Equal(originalActivity, afterRename.ActivityAtUtc);
            Assert.Equal(originalActivity, Assert.Single(await repository.GetAllAsync(root, token)).ActivityAtUtc);

            afterRename.LastActivityAtUtc = afterRename.UpdatedAtUtc = originalActivity.AddHours(2);
            await repository.SaveCheckpointAsync(root, afterRename, token);
            var freshRepository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            Assert.Equal(afterRename.LastActivityAtUtc, Assert.Single(await freshRepository.GetAllAsync(root, token)).LastActivityAtUtc);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConcurrentSaves_LeaveOneValidDocumentWithoutSharedTemporaryFiles()
    {
        var root = CreateRoot();
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            await Task.WhenAll(Enumerable.Range(0, 16).Select(index => repository.SaveAsync(root, new SavedChatDocument
            {
                Id = chat.Id,
                Title = chat.Title,
                CreatedAtUtc = chat.CreatedAtUtc,
                UpdatedAtUtc = chat.UpdatedAtUtc.AddSeconds(index),
                Launch = chat.Launch
            }, TestContext.Current.CancellationToken)));

            var path = Path.Combine(root, $"{chat.Id:N}.json");
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            Assert.Equal(chat.Id, document.RootElement.GetProperty("id").GetGuid());
            Assert.Empty(Directory.EnumerateFiles(root, "*.tmp-*"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConcurrentCheckpointAndRename_RetainsManualTitleAndLatestTranscript()
    {
        var root = CreateRoot();
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            await repository.SaveAsync(root, chat, TestContext.Current.CancellationToken);

            var checkpoint = new SavedChatDocument
            {
                Id = chat.Id,
                Title = "Automatic title",
                CreatedAtUtc = chat.CreatedAtUtc,
                UpdatedAtUtc = DateTime.UtcNow,
                Launch = chat.Launch,
                Messages = [new AppChatMessage("latest", DateTime.Now, AppChatRole.Assistant)]
            };
            await Task.WhenAll(
                repository.UpdateAsync(root, chat.Id, current =>
                {
                    current.Title = "Manual title";
                    current.IsTitleManual = true;
                    return current;
                }, TestContext.Current.CancellationToken),
                repository.SaveCheckpointAsync(root, checkpoint, TestContext.Current.CancellationToken));
            await repository.SaveCheckpointAsync(root, checkpoint, TestContext.Current.CancellationToken);

            var saved = await repository.GetAsync(root, chat.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(saved);
            Assert.Equal("Manual title", saved.Title);
            Assert.True(saved.IsTitleManual);
            Assert.Equal("latest", Assert.Single(saved.Messages).Content);
            Assert.Empty(Directory.EnumerateFiles(root, "*.tmp-*"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DeleteAsync_RemovesOnlyTheRequestedSavedChat()
    {
        var root = CreateRoot();
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var deleted = CreateChat();
            var retained = CreateChat();
            await repository.SaveAsync(root, deleted, TestContext.Current.CancellationToken);
            await repository.SaveAsync(root, retained, TestContext.Current.CancellationToken);

            await repository.DeleteAsync(root, deleted.Id, TestContext.Current.CancellationToken);

            Assert.Null(await repository.GetAsync(root, deleted.Id, TestContext.Current.CancellationToken));
            Assert.NotNull(await repository.GetAsync(root, retained.Id, TestContext.Current.CancellationToken));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConcurrentDeleteAndUpdateCheckpoint_LeavesTheDeletedChatAbsent()
    {
        var root = CreateRoot();
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            await repository.SaveAsync(root, chat, TestContext.Current.CancellationToken);

            await Task.WhenAll(
                repository.DeleteAsync(root, chat.Id, TestContext.Current.CancellationToken),
                repository.UpdateCheckpointAsync(root, new SavedChatDocument
                {
                    Id = chat.Id,
                    Title = chat.Title,
                    CreatedAtUtc = chat.CreatedAtUtc,
                    UpdatedAtUtc = DateTime.UtcNow,
                    Launch = chat.Launch
                }, TestContext.Current.CancellationToken));

            Assert.Null(await repository.GetAsync(root, chat.Id, TestContext.Current.CancellationToken));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CatalogTracksInternalAndExternalChangesAndSkipsCorruptDocuments()
    {
        var root = CreateRoot();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            await repository.SaveAsync(root, chat, token);
            Assert.Equal("Chat", Assert.Single(await repository.GetAllAsync(root, token)).Title);
            await repository.UpdateAsync(root, chat.Id, current =>
            {
                current.Title = "Next";
                return current;
            }, token);
            Assert.Equal("Next", Assert.Single(await repository.GetAllAsync(root, token)).Title);

            var path = Path.Combine(root, $"{chat.Id:N}.json");
            var document = JsonNode.Parse(await File.ReadAllTextAsync(path, token))!.AsObject();
            document["title"] = "Externally edited";
            await File.WriteAllTextAsync(path, document.ToJsonString(), token);
            await File.WriteAllTextAsync(Path.Combine(root, "bad-array.json"), "[]", token);
            await File.WriteAllTextAsync(Path.Combine(root, "bad-date.json"),
                """{"id":"00000000-0000-0000-0000-000000000001","title":"bad","createdAtUtc":"not a date","updatedAtUtc":"2025-01-01T00:00:00Z","launch":{"agentName":"agent"}}""", token);
            await File.WriteAllTextAsync(Path.Combine(root, "bad-id.json"),
                """{"id":123,"title":"bad","updatedAtUtc":"2025-01-01T00:00:00Z","launch":{"agentName":"agent"}}""", token);
            Assert.Equal("Externally edited", Assert.Single(await repository.GetAllAsync(root, token)).Title);
            File.Delete(path);
            Assert.Empty(await repository.GetAllAsync(root, token));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task UpdateCannotOverwriteNewerDocumentFormat()
    {
        var root = CreateRoot();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var repository = new FileSavedChatRepository(NullLogger<FileSavedChatRepository>.Instance);
            var chat = CreateChat();
            chat.FormatVersion = SavedChatDocument.CurrentFormatVersion + 1;
            await repository.SaveAsync(root, chat, token);
            await Assert.ThrowsAsync<InvalidDataException>(() => repository.GetAsync(root, chat.Id, token));
            await Assert.ThrowsAsync<InvalidDataException>(() => repository.UpdateAsync(root, chat.Id, current => current, token));
            await Assert.ThrowsAsync<InvalidDataException>(() => repository.SaveCheckpointAsync(root, chat, token));
        }
        finally { Directory.Delete(root, true); }
    }

    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static SavedChatDocument CreateChat() => new()
    {
        Id = Guid.NewGuid(),
        ParentChatId = Guid.NewGuid(),
        Title = "Chat",
        CreatedAtUtc = DateTime.UtcNow,
        UpdatedAtUtc = DateTime.UtcNow,
        Launch = new SavedChatLaunchSnapshot
        {
            RuntimeReference = new SavedChatRuntimeReference("SavedAgent", Guid.NewGuid().ToString()),
            AgentName = "Test Agent"
        }
    };
}
