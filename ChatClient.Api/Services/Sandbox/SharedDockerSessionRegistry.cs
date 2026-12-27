using ChatClient.Application.Services.Sandbox;
using Microsoft.Agents.AI.Tools.Shell;

namespace ChatClient.Api.Services.Sandbox;

/// <summary>One Docker owner per saved ToDot; each topic gets its own exec shell and lease.</summary>
public sealed class SharedDockerSessionRegistry : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, Entry> _owners = [];
    private bool _disposed;

    private sealed class Entry(DockerShellExecutor owner, string root, Guid profileId, string configuration)
    {
        public DockerShellExecutor Owner { get; } = owner;
        public string Root { get; } = root;
        public Guid ProfileId { get; } = profileId;
        public string Configuration { get; } = configuration;
        public int Leases { get; set; }
    }

    internal async Task<ISandbox> AcquireAsync(Guid toDotId, DockerSandboxDefinition definition,
        SandboxCreateContext context, string root, string configuration, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_owners.TryGetValue(toDotId, out var entry))
            {
                if (!DockerSandboxProvider.TryParseUser(definition.User, out var user))
                    throw new InvalidOperationException("Invalid Docker sandbox user.");
                var options = DockerSandboxProvider.BuildExecutorOptions(definition,
                    context with { SessionId = toDotId.ToString("N"), WorkspacePath = root }, user,
                    DockerSandboxProvider.CreateContainerName(toDotId.ToString("N")));
                var owner = new DockerShellExecutor(DockerSandboxProvider.ResolveDockerBinaryPath(), options);
                try
                { await owner.InitializeAsync(token); }
                catch { await owner.DisposeAsync(); throw; }
                entry = new Entry(owner, root, context.ProfileId, configuration);
                _owners.Add(toDotId, entry);
            }
            else if (!string.Equals(entry.Root, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
                     entry.ProfileId != context.ProfileId || entry.Configuration != configuration)
                throw new InvalidOperationException("ToDot's shared sandbox configuration changed. Close its active topics before starting with the new profile.");

            var workdir = "/workspace/" + Path.GetFileName(context.WorkspacePath);
            var executor = new LocalShellExecutor(new LocalShellExecutorOptions
            {
                ShellArgv = [entry.Owner.DockerBinaryPath, "exec", "-i", "-w", workdir,
                    "-e", $"OLLAMACHAT_SESSION_ID={context.SessionId}",
                    "-e", "OLLAMACHAT_WORKSPACE_ROOT=/workspace",
                    "-e", $"OLLAMACHAT_WORKING_DIRECTORY={workdir}",
                    entry.Owner.ContainerName, "bash", "--noprofile", "--norc"],
                Mode = ShellMode.Persistent,
                DisableWorkingDirectoryResetOnEachCall = true,
                Timeout = TimeSpan.FromSeconds(definition.CommandTimeoutSeconds),
                MaxOutputBytes = definition.MaxOutputKb * 1024
            });
            entry.Leases++;
            return new DockerSandbox(context.WorkspacePath, executor, workdir, () => ReleaseAsync(toDotId, entry),
                workspaceRootPath: root, containerWorkspaceRootPath: "/workspace");
        }
        finally { _gate.Release(); }
    }

    private async ValueTask ReleaseAsync(Guid id, Entry entry)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_owners.TryGetValue(id, out var current) || !ReferenceEquals(current, entry))
                return;
            if (--entry.Leases != 0)
                return;
            _owners.Remove(id);
            await entry.Owner.DisposeAsync();
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed)
                return;
            _disposed = true;
            foreach (var owner in _owners.Values)
                await owner.Owner.DisposeAsync();
            _owners.Clear();
        }
        finally { _gate.Release(); }
    }
}
