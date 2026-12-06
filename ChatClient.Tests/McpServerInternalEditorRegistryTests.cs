using ChatClient.Api.Client.Components;
using ChatClient.Api.Client.Services;
using ChatClient.Api.Services.BuiltIn;

namespace ChatClient.Tests;

public class McpServerInternalEditorRegistryTests
{
    [Fact]
    public void TryGetEditor_UserProfileServer_ReturnsRegisteredEditor()
    {
        var registry = new McpServerInternalEditorRegistry();

        var found = registry.TryGetEditor(BuiltInUserProfileMcpServerTools.Descriptor, out var registration);

        Assert.True(found);
        Assert.NotNull(registration);
        Assert.Equal("User Profile", registration.Title);
        Assert.Equal(typeof(UserProfileInternalEditor), registration.ComponentType);
    }

    [Fact]
    public void TryGetEditor_BuiltInServerWithoutEditor_ReturnsFalse()
    {
        var registry = new McpServerInternalEditorRegistry();

        var found = registry.TryGetEditor(BuiltInWebMcpServerTools.Descriptor, out var registration);

        Assert.False(found);
        Assert.Null(registration);
    }
}
