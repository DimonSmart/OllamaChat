using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public sealed class AgentModeProviderProfileService(IAgentModeProviderProfileRepository repository) : ProfileService<AgentModeProviderProfile>(repository, "Agent Mode Provider"), IAgentModeProviderProfileService
{
    private const string AvailableModesPlaceholder = "{available_modes}";
    private const string CurrentModePlaceholder = "{current_mode}";
    protected override void NormalizeAndValidateFields(AgentModeProviderProfile profile)
    {
        profile.Instructions = NormalizeOptionalText(profile.Instructions);
        profile.DefaultMode = NormalizeOptionalText(profile.DefaultMode);
        profile.Modes ??= [];

        if (profile.Modes.Count == 0)
            throw new ArgumentException("At least one mode is required.", nameof(profile));

        var modeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mode in profile.Modes)
        {
            mode.Name = mode.Name?.Trim() ?? string.Empty;
            mode.Instructions = mode.Instructions?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(mode.Name))
                throw new ArgumentException("Each mode requires a name.", nameof(profile));
            if (string.IsNullOrWhiteSpace(mode.Instructions))
                throw new ArgumentException($"Mode '{mode.Name}' requires instructions.", nameof(profile));
            if (!modeNames.Add(mode.Name))
                throw new ArgumentException($"A mode named '{mode.Name}' already exists.", nameof(profile));
        }

        if (string.IsNullOrWhiteSpace(profile.DefaultMode) || !profile.Modes.Any(mode => string.Equals(mode.Name, profile.DefaultMode, StringComparison.Ordinal)))
            throw new ArgumentException("Default mode must exactly match one of the configured modes.", nameof(profile));
        if (profile.Instructions is not null && (!profile.Instructions.Contains(AvailableModesPlaceholder, StringComparison.Ordinal) || !profile.Instructions.Contains(CurrentModePlaceholder, StringComparison.Ordinal)))
            throw new ArgumentException("Custom provider instructions must contain {available_modes} and {current_mode}.", nameof(profile));
    }
}
