namespace ChatClient.Domain.Models;

/// <summary>A registration points to an external directory or an immutable managed installation.</summary>
public sealed class LocalMarkdownPlugin
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Directory { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public ManagedPluginSource? Source { get; set; }
}

public sealed record ManagedPluginSource(string Repository, string Ref, string PackagePath, string Name, string ContentHash);

public sealed record LocalMarkdownPluginInspection(
    Guid Id,
    string Directory,
    bool Enabled,
    string Name,
    string Version,
    string Description,
    string? SkillsDirectory,
    IReadOnlyList<string> Skills,
    IReadOnlyList<string> Diagnostics,
    bool Portable = false,
    string? DisplayName = null,
    IReadOnlyList<string>? Warnings = null,
    ManagedPluginSource? Source = null);
