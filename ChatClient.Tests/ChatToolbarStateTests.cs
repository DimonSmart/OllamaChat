using ChatClient.Api.Client.Services;

namespace ChatClient.Tests;

public sealed class ChatToolbarStateTests
{
    [Fact]
    public async Task DisposalOfPreviousViewDoesNotClearCurrentSessionControls()
    {
        var toolbar = new ChatToolbarState();
        var previous = new object();
        var current = new object();
        var invoked = false;
        toolbar.Update(true, false, false, false, () => Task.CompletedTask,
            () => Task.CompletedTask, _ => Task.CompletedTask, previous);
        toolbar.Update(true, false, true, false, () => { invoked = true; return Task.CompletedTask; },
            () => Task.CompletedTask, _ => Task.CompletedTask, current);

        toolbar.Clear(previous);
        Assert.True(toolbar.IsAvailable);
        Assert.True(toolbar.HasTrace);
        await toolbar.ToggleSessionStateAsync();
        Assert.True(invoked);
        toolbar.Clear(current);
        Assert.False(toolbar.IsAvailable);
    }
}
