namespace ChatClient.Domain.Models;

public sealed class SandboxProfile : IProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string ProviderType { get; set; } = string.Empty;
    public string Configuration { get; set; } = string.Empty;
    public bool AutoApproveShellCommands { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
