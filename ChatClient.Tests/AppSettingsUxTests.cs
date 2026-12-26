using ChatClient.Api.Client.Pages;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using System.Reflection;

namespace ChatClient.Tests;

public sealed class AppSettingsUxTests
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public async Task SavingVisibleSettingsPreservesReservedChatTitleConfiguration()
    {
        var titleServerId = Guid.NewGuid();
        var loaded = new UserSettings
        {
            UserName = "Before",
            SavedChats = new SavedChatsSettings
            {
                TitleGeneration = new ChatTitleGenerationSettings
                {
                    ServerId = titleServerId,
                    ModelName = "existing-title-model",
                    Prompt = "existing prompt"
                }
            }
        };
        var settings = new Mock<IUserSettingsService>();
        settings.Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(loaded);
        UserSettings? saved = null;
        settings.Setup(s => s.SaveSettingsAsync(It.IsAny<UserSettings>(), It.IsAny<CancellationToken>()))
            .Callback<UserSettings, CancellationToken>((value, _) => saved = value)
            .Returns(Task.CompletedTask);
        var voice = new Mock<IVoiceInputService>();
        voice.Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new VoiceInputSettings());
        voice.Setup(s => s.GetStorageInfoAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new VoiceInputStorageInfo());

        var agents = new Mock<IAgentTemplateService>();
        agents.Setup(s => s.GetAllAsync()).ReturnsAsync(Array.Empty<AgentTemplateDefinition>());
        var workspaces = new Mock<IWorkspaceService>();
        workspaces.Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<WorkspaceDefinition>());
        var profiles = new Mock<ISandboxProfileService>();
        profiles.Setup(s => s.GetAllAsync()).ReturnsAsync(Array.Empty<SandboxProfile>());
        var page = new AppSettings();
        SetService(page, "AgentService", agents.Object);
        SetService(page, "WorkspaceService", workspaces.Object);
        SetService(page, "SandboxProfiles", profiles.Object);
        SetService(page, "UserSettingsService", settings.Object);
        SetService(page, "VoiceInputService", voice.Object);
        SetService(page, "Snackbar", Mock.Of<ISnackbar>());
        SetService(page, "Logger", NullLogger<AppSettings>.Instance);
        await (Task)typeof(AppSettings).GetMethod("LoadSettings", InstanceMembers)!.Invoke(page, null)!;

        var model = (UserSettings)typeof(AppSettings).GetField("_settings", InstanceMembers)!.GetValue(page)!;
        model.UserName = "Edited name";
        var success = await (Task<bool>)typeof(AppSettings).GetMethod("SaveSettings", InstanceMembers)!.Invoke(page, null)!;

        Assert.True(success);
        Assert.NotNull(saved);
        Assert.Equal("Edited name", saved.UserName);
        Assert.Equal(titleServerId, saved.SavedChats.TitleGeneration.ServerId);
        Assert.Equal("existing-title-model", saved.SavedChats.TitleGeneration.ModelName);
        Assert.Equal("existing prompt", saved.SavedChats.TitleGeneration.Prompt);
    }

    [Fact]
    public void OldAppearanceRouteUsesTheCombinedSettingsPage()
    {
        var routes = typeof(AppSettings).GetCustomAttributes<RouteAttribute>().Select(a => a.Template).ToArray();
        Assert.Contains("/app-settings", routes);
        Assert.Contains("/appearance", routes);
    }

    private static void SetService(AppSettings page, string property, object service) =>
        typeof(AppSettings).GetProperty(property, InstanceMembers)!.SetValue(page, service);
}
