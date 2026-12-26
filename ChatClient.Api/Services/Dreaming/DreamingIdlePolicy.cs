using ChatClient.Domain.Models;

namespace ChatClient.Api.Services.Dreaming;

internal static class DreamingIdlePolicy
{
    internal static bool TryGetCutoff(SavedChatsSettings settings, DateTime nowUtc, out DateTime cutoffUtc)
    {
        cutoffUtc = default;
        if (!settings.AutoSaveEnabled || !settings.DreamingEnabled ||
            !SavedChatsSettings.IsValidDreamingIdleMinutes(settings.DreamingIdleMinutes))
            return false;

        cutoffUtc = nowUtc.AddMinutes(-settings.DreamingIdleMinutes);
        return true;
    }
}
