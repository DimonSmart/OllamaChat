using ChatClient.Api.Services;
namespace ChatClient.Tests;

public sealed class ChatTitleUxTests
{
    [Fact]
    public void NormalTitleKeepsMoreThan32Characters()
    {
        const string title = "Create a test note about the workspace and recent files";
        Assert.Equal(title, new FirstMessageChatTitleGenerator().Generate(title));
    }
    [Fact]
    public void BoundTitleByUnicodeTextElements()
    {
        var title = string.Concat(Enumerable.Repeat("👩‍💻", 100));
        Assert.Equal(string.Concat(Enumerable.Repeat("👩‍💻", 80)), new FirstMessageChatTitleGenerator().Generate(title));
    }
}
