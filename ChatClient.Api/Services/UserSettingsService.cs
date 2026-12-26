using ChatClient.Application.Repositories;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public class UserSettingsService(IUserSettingsRepository repository, ILogger<UserSettingsService> logger, ILlmServerConfigService llmServerConfigService) : IUserSettingsService
{
    private readonly IUserSettingsRepository _repository = repository;
    private readonly ILogger<UserSettingsService> _logger = logger;
    private readonly ILlmServerConfigService _llmServerConfigService = llmServerConfigService;

    public async Task<UserSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _repository.GetAsync(cancellationToken) ?? new UserSettings();
        var updated = false;

        if (settings.DefaultModel.ServerId is null)
        {
            var servers = await _llmServerConfigService.GetAllAsync();
            var defaultServer = servers.FirstOrDefault(s => s.ServerType == ServerType.Ollama);
            if (defaultServer != null)
            {
                settings.DefaultModel = settings.DefaultModel with { ServerId = defaultServer.Id };
                updated = true;
            }
        }

        settings.Embedding ??= new EmbeddingSettings();
        settings.VoiceInput ??= new VoiceInputSettings();
        settings.SavedChats ??= new SavedChatsSettings();
        settings.ToDotRouting ??= new ToDotRoutingSettings();
        settings.ToDotRouting.AgentTemplateIds ??= [];
        settings.SavedChats.TitleGeneration ??= new ChatTitleGenerationSettings();
        if (!SavedChatsSettings.IsValidDreamingIdleMinutes(settings.SavedChats.DreamingIdleMinutes))
        {
            settings.SavedChats.DreamingIdleMinutes = SavedChatsSettings.DefaultDreamingIdleMinutes;
            updated = true;
        }

        if (updated || !_repository.Exists)
            await SaveSettingsAsync(settings, cancellationToken);

        return settings;
    }

    public async Task SaveSettingsAsync(UserSettings settings, CancellationToken cancellationToken = default)
    {
        settings.ToDotRouting ??= new ToDotRoutingSettings();
        settings.ToDotRouting.AgentTemplateIds = (settings.ToDotRouting.AgentTemplateIds ?? [])
            .Where(id => id != Guid.Empty && id != ToDotAgentDefinitions.ToDotId && id != ToDotAgentDefinitions.TopicId).Distinct().Take(32).ToList();
        if (!SavedChatsSettings.IsValidDreamingIdleMinutes(settings.SavedChats.DreamingIdleMinutes))
            throw new ArgumentOutOfRangeException(nameof(settings.SavedChats.DreamingIdleMinutes),
                $"Dreaming inactivity must be between {SavedChatsSettings.MinimumDreamingIdleMinutes} and {SavedChatsSettings.MaximumDreamingIdleMinutes} minutes.");
        try
        {
            await _repository.SaveAsync(settings, cancellationToken);
            _logger.LogInformation("User settings saved successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving user settings");
            throw;
        }
    }

    public async Task SaveVoiceInputSettingsAsync(VoiceInputSettings voiceInputSettings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(voiceInputSettings);

        var settings = await GetSettingsAsync(cancellationToken);
        settings.VoiceInput = new VoiceInputSettings
        {
            IsEnabled = voiceInputSettings.IsEnabled,
            Status = voiceInputSettings.Status,
            ModelType = voiceInputSettings.ModelType,
            RecognitionLanguage = voiceInputSettings.RecognitionLanguage,
            ErrorMessage = voiceInputSettings.ErrorMessage
        };

        await SaveSettingsAsync(settings, cancellationToken);
    }
}

