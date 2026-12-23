using System.Reflection;
using ChatClient.Api.Client.Pages;
using ChatClient.Application.Services;
using ChatClient.Domain.Models;
using Moq;
using MudBlazor;

namespace ChatClient.Tests;

public sealed class PluginAssignmentUxTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static |
        BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void AddPlugin_RequiresExplicitSourceAndFolderBeforeConnecting()
    {
        using var page = new Plugins();
        Call(page, "OpenAdd");
        Assert.True(Field<bool>(page, "adding"));
        Assert.Equal("Find plugins", Property<string>(page, "AddActionLabel"));
        Assert.True(Property<bool>(page, "AddActionDisabled"));

        SetField(page, "repository", "owner/repository");
        Assert.False(Property<bool>(page, "AddActionDisabled"));
        var source = page.GetType().GetField("addSource", Members)!;
        source.SetValue(page, Enum.Parse(source.FieldType, "LocalFolder"));
        Assert.Equal("Connect folder", Property<string>(page, "AddActionLabel"));
        Assert.True(Property<bool>(page, "AddActionDisabled"));

        SetField(page, "directory", "/plugins/example");
        Assert.False(Property<bool>(page, "AddActionDisabled"));
        Call(page, "CloseAdd");
        Assert.False(Field<bool>(page, "adding"));
    }

    [Fact]
    public async Task ConnectFolder_RegistersExplicitFolderAndRefreshesInstalledList()
    {
        using var page = new Plugins();
        var registration = new LocalMarkdownPlugin { Directory = "/plugins/example" };
        var inspected = Inspect(registration.Id, "Example");
        var registry = new Mock<ILocalMarkdownPluginService>();
        registry.Setup(x => x.RegisterAsync(registration.Directory)).ReturnsAsync(registration);
        registry.Setup(x => x.GetAllAsync()).ReturnsAsync(new[] { registration });
        registry.Setup(x => x.Inspect(registration)).Returns(inspected);
        var profiles = new Mock<IAgentSkillsProfileService>();
        profiles.Setup(x => x.GetAllAsync()).ReturnsAsync(Array.Empty<AgentSkillsProfile>());
        SetProperty(page, "PluginService", registry.Object);
        SetProperty(page, "Profiles", profiles.Object);
        SetProperty(page, "Snackbar", Mock.Of<ISnackbar>());

        Call(page, "OpenAdd");
        var source = page.GetType().GetField("addSource", Members)!;
        source.SetValue(page, Enum.Parse(source.FieldType, "LocalFolder"));
        SetField(page, "directory", registration.Directory);

        registry.Verify(x => x.RegisterAsync(It.IsAny<string>()), Times.Never);
        await (Task)Call(page, "AddAsync")!;
        registry.Verify(x => x.RegisterAsync(registration.Directory), Times.Once);
        Assert.False(Field<bool>(page, "adding"));
        Assert.Equal(inspected, Assert.Single(Field<List<LocalMarkdownPluginInspection>>(page, "plugins")));
    }

    [Fact]
    public void PluginContext_PreselectsOnlyDraftWithoutChangingExistingProfile()
    {
        var requested = Guid.NewGuid();
        var existingId = Guid.NewGuid();
        var unrelatedId = Guid.NewGuid();
        var page = new AgentSkillsProfiles { RequestedPluginId = requested };
        SetField(page, "availablePlugins", new List<LocalMarkdownPluginInspection> { Inspect(requested, "Example") });
        Call(page, "Create");
        var created = Field<AgentSkillsProfile>(page, "model");
        Assert.Equal(Guid.Empty, created.Id);
        Assert.Equal(requested, Assert.Single(created.PluginIds));

        var existing = new AgentSkillsProfile { Id = existingId, Name = "Existing", PluginIds = [unrelatedId] };
        Call(page, "IncludeFocusedPlugin", existing);
        var draft = Field<AgentSkillsProfile>(page, "model");
        Assert.Equal(existingId, draft.Id);
        Assert.Equal(new[] { unrelatedId, requested }, draft.PluginIds);
        Assert.Equal(unrelatedId, Assert.Single(existing.PluginIds));
    }

    [Fact]
    public void AgentAssignmentLink_UsesDraftPreselectionOnlyForNewAssignment()
    {
        var agent = new AgentTemplateDefinition { AgentName = "Assistant" };
        var profile = Guid.NewGuid();
        var page = new AgentSkillsProfiles();
        var assign = (string)Call(page, "AgentEditUrl", agent, profile)!;
        Assert.Equal($"/agent-templates?edit={agent.Id:D}&skillsProfile={profile:D}", assign);
        Assert.Null(agent.SkillsProviderProfileId);

        agent.SkillsProviderProfileId = profile;
        Assert.Equal($"/agent-templates?edit={agent.Id:D}", Call(page, "AgentEditUrl", agent, profile));
    }

    [Fact]
    public void MoveSource_ReordersPatternDraftTogetherWithItsDirectory()
    {
        var page = new AgentSkillsProfiles();
        var profile = new AgentSkillsProfile
        {
            Name = "Profile",
            FileSources =
            [
                new SkillFileSource { Directory = "one", Patterns = ["one/**/SKILL.md"] },
                new SkillFileSource { Directory = "two", Patterns = ["two/**/SKILL.md"] }
            ]
        };
        Call(page, "Edit", profile);
        Call(page, "MoveSource", 1, -1);
        Assert.Equal(new[] { "two", "one" }, Field<AgentSkillsProfile>(page, "model").FileSources.Select(source => source.Directory));
        Assert.Equal(new[] { "two/**/SKILL.md", "one/**/SKILL.md" }, Field<List<string>>(page, "patterns"));
        Assert.Equal("one", profile.FileSources[0].Directory);
    }

    private static LocalMarkdownPluginInspection Inspect(Guid id, string name) =>
        new(id, "/plugins/example", true, name, "1.0", "Example plugin", "/plugins/example/skills", ["review"], []);

    private static object? Call(object target, string name, params object[] args) =>
        target.GetType().GetMethod(name, Members)!.Invoke(target, args);

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, Members)!.GetValue(target)!;

    private static T Property<T>(object target, string name) =>
        (T)target.GetType().GetProperty(name, Members)!.GetValue(target)!;

    private static void SetProperty(object target, string name, object value) =>
        target.GetType().GetProperty(name, Members)!.SetValue(target, value);

    private static void SetField(object target, string name, object value) =>
        target.GetType().GetField(name, Members)!.SetValue(target, value);
}
