using ChatClient.Domain.Models;

namespace ChatClient.Api.Services;

public sealed class McpServerSessionContext(McpServerSessionBinding? binding = null)
{
    public McpServerSessionBinding? Binding { get; private set; } = binding?.Clone();

    internal void SetBinding(McpServerSessionBinding? value) => Binding = value?.Clone();
}
