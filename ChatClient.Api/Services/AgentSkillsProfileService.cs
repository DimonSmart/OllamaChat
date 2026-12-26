using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public sealed class AgentSkillsProfileService(IAgentSkillsProfileRepository repository) : ProfileService<AgentSkillsProfile>(repository, "Skills Provider"), IAgentSkillsProfileService
{
    protected override void NormalizeAndValidateFields(AgentSkillsProfile profile)
    {
        profile.PluginIds = (profile.PluginIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        profile.FileSources ??= [];
        foreach (var source in profile.FileSources)
        {
            source.Directory = source.Directory?.Trim() ?? string.Empty;
            source.Patterns = (source.Patterns ?? []).Select(x => x?.Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x)).Cast<string>().ToList();
            if (string.IsNullOrWhiteSpace(source.Directory))
                throw new ArgumentException("Skill source directory is required.", nameof(profile));
            if (source.Patterns.Count == 0)
                throw new ArgumentException("Each skill source requires at least one pattern.", nameof(profile));
            if (!Path.IsPathFullyQualified(source.Directory) &&
                source.Directory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(x => x == ".."))
                throw new ArgumentException("Relative skill source directories cannot leave the workspace.", nameof(profile));
            if (source.Patterns.Any(Path.IsPathFullyQualified))
                throw new ArgumentException("Skill patterns must be relative.", nameof(profile));
        }
    }
}
