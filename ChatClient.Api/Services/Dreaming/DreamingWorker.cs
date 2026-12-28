using ChatClient.Api.Client.Services.Agentic;
using ChatClient.Application.Repositories;
using ChatClient.Application.Services;

namespace ChatClient.Api.Services.Dreaming;

/// <summary>Low-priority background consolidation of stable, idle saved chats, including closed chats.</summary>
internal sealed class DreamingWorker(DreamingService dreaming, ISavedChatRepository repository,
    IUserSettingsService settings, ChatManager manager, ILogger<DreamingWorker> logger, TimeProvider clock) : BackgroundService
{
    private readonly Dictionary<(string Root, Guid Id), DateTime> checkedAt = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The scan cadence is an internal implementation detail, not the inactivity threshold.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ScanOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Dreaming scan failed: {ErrorType}", ex.GetType().Name);
            }
        }
    }

    internal async Task ScanOnceAsync(CancellationToken token)
    {
        var config = (await settings.GetSettingsAsync(token)).SavedChats;
        if (!DreamingIdlePolicy.TryGetCutoff(config, clock.GetUtcNow().UtcDateTime, out var cutoffUtc))
            return;

        var roots = manager.GetSessions().Select(s => s.Runtime.SavedStorageRoot)
            .Append(config.StorageRoot).OfType<string>().Select(Path.GetFullPath)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var root in roots)
            foreach (var summary in await repository.GetAllAsync(root, token))
            {
                var activity = summary.ActivityAtUtc;
                if (summary.RuntimeReference?.Kind != "SavedAgent" || activity > cutoffUtc ||
                    !manager.IsIdleForDreaming(summary.Id, cutoffUtc) ||
                    checkedAt.TryGetValue((root, summary.Id), out var prior) && prior == activity)
                    continue;
                try
                {
                    // A null result means the chat became active or the scan was deferred.
                    // Do not remember it as processed: it can become idle later.
                    if (await dreaming.ConsolidateAsync(root, summary.Id, token, activity) == 0)
                        checkedAt[(root, summary.Id)] = activity;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Retry at the next normal scan, without marking a failed inference as processed.
                    logger.LogWarning("Dreaming failed for chat {ChatId}: {ErrorType}", summary.Id, ex.GetType().Name);
                }
            }
    }
}
