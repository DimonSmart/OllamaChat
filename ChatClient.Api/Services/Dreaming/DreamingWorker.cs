using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;

namespace ChatClient.Api.Services.Dreaming;

/// <summary>Low-priority background consolidation of stable, idle saved chats, including closed chats.</summary>
internal sealed class DreamingWorker(DreamingService dreaming, ISavedChatRepository repository,
    IUserSettingsService settings, ChatManager manager, ILogger<DreamingWorker> logger) : BackgroundService
{
    private readonly Dictionary<(string Root, Guid Id), DateTime> checkedAt = new();
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (!await dreaming.IsEnabledAsync(stoppingToken)) continue;
                var configured = (await settings.GetSettingsAsync(stoppingToken)).SavedChats.StorageRoot;
                var roots = manager.GetSessions().Select(s => s.Runtime.SavedStorageRoot)
                    .Append(configured).OfType<string>().Select(Path.GetFullPath).Distinct();
                foreach (var root in roots)
                foreach (var summary in await repository.GetAllAsync(root, stoppingToken))
                {
                    if (summary.RuntimeReference?.Kind != "SavedAgent" ||
                        DateTime.UtcNow - summary.UpdatedAtUtc < TimeSpan.FromSeconds(30) ||
                        manager.GetSession(summary.Id) is { Status: not OpenChatStatus.Idle } ||
                        checkedAt.TryGetValue((root, summary.Id), out var prior) && prior == summary.UpdatedAtUtc)
                        continue;
                    try
                    {
                        if (await dreaming.ConsolidateAsync(root, summary.Id, stoppingToken) == 0)
                            checkedAt[(root, summary.Id)] = summary.UpdatedAtUtc;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Do not repeatedly send the same historical data to a failed model.
                        checkedAt[(root, summary.Id)] = summary.UpdatedAtUtc;
                        logger.LogWarning("Dreaming failed for chat {ChatId}: {ErrorType}", summary.Id, ex.GetType().Name);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Dreaming scan failed: {ErrorType}", ex.GetType().Name);
            }
        }
    }
}
