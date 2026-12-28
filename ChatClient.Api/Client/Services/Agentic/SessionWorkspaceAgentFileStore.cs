using Microsoft.Agents.AI;

#pragma warning disable MAAI001

namespace ChatClient.Api.Client.Services.Agentic;

/// <summary>Delegates every operation to one immutable framework store snapshot.</summary>
public sealed class SessionWorkspaceAgentFileStore : AgentFileStore
{
    private AgentFileStore _inner;
    private readonly bool _strictWorkspaceBoundary;
    private readonly string? _sharedRoot;
    private readonly string? _physicalRoot;
    internal const string SharedRootAlias = "@workspace";

    public SessionWorkspaceAgentFileStore(string workspace, bool strictWorkspaceBoundary = false, string? sharedRoot = null)
    {
        WorkspacePath = ValidateWorkspace(workspace);
        _sharedRoot = sharedRoot is null ? null : ValidateWorkspace(sharedRoot);
        _strictWorkspaceBoundary = strictWorkspaceBoundary || _sharedRoot is not null;
        if (_strictWorkspaceBoundary)
            _physicalRoot = ResolvePhysicalDirectory(WorkspaceRootPath);
        if (_sharedRoot is not null)
        {
            CheckPath(Path.GetRelativePath(_sharedRoot, WorkspacePath));
        }
        _inner = new FileSystemAgentFileStore(WorkspaceRootPath);
    }

    public string WorkspacePath { get; private set; }
    public string WorkspaceRootPath => _sharedRoot ?? WorkspacePath;

    public void SetWorkspace(string workspace)
    {
        if (_strictWorkspaceBoundary)
            throw new InvalidOperationException("This isolated workspace cannot be changed during execution.");
        var normalized = ValidateWorkspace(workspace);
        Interlocked.Exchange(ref _inner, new FileSystemAgentFileStore(normalized));
        WorkspacePath = normalized;
    }

    public override Task WriteAsync(string path, string content, CancellationToken cancellationToken = default)
    {
        path = ResolvePath(path);
        return Volatile.Read(ref _inner).WriteAsync(path, content, cancellationToken);
    }

    public override Task<string?> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        path = ResolvePath(path);
        return Volatile.Read(ref _inner).ReadAsync(path, cancellationToken);
    }

    public override Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        path = ResolvePath(path);
        return Volatile.Read(ref _inner).DeleteAsync(path, cancellationToken);
    }

    public override Task<IReadOnlyList<FileStoreEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default)
    {
        directory = ResolvePath(directory);
        return Volatile.Read(ref _inner).ListChildrenAsync(directory, cancellationToken);
    }

    public override Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        path = ResolvePath(path);
        return Volatile.Read(ref _inner).FileExistsAsync(path, cancellationToken);
    }

    public override Task<IReadOnlyList<FileSearchResult>> SearchAsync(string directory, string regexPattern, string? globPattern, bool recursive, CancellationToken cancellationToken = default)
    {
        directory = ResolvePath(directory);
        return Volatile.Read(ref _inner).SearchAsync(directory, regexPattern, globPattern, recursive, cancellationToken);
    }

    public override Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        path = ResolvePath(path);
        return Volatile.Read(ref _inner).CreateDirectoryAsync(path, cancellationToken);
    }

    private string ResolvePath(string path)
    {
        if (_sharedRoot is not null)
        {
            // MAF accepts relative paths only (no absolute paths or parent segments).
            // Use one explicit root-relative namespace, leaving unqualified names topic-relative.
            var normalized = path.Replace('\\', '/');
            if (Path.IsPathRooted(normalized) || normalized.StartsWith('/') ||
                normalized.Split('/').Any(part => part is "." or "..") || normalized.Contains(':'))
                throw new UnauthorizedAccessException("Use a relative topic path or @workspace/path.");
            path = normalized == SharedRootAlias ? string.Empty
                : normalized.StartsWith(SharedRootAlias + "/", StringComparison.Ordinal) ? normalized[(SharedRootAlias.Length + 1)..]
                : Path.Combine(Path.GetRelativePath(_sharedRoot, WorkspacePath), normalized);
        }
        CheckPath(path);
        return path;
    }

    private void CheckPath(string path)
    {
        if (!_strictWorkspaceBoundary)
            return;

        var root = WorkspaceRootPath;
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
            !ChatSessionRuntimeBuilder.HaveSameWorkspace(_physicalRoot!, ResolvePhysicalDirectory(root)))
            throw new UnauthorizedAccessException("The isolated workspace root or its ancestors have changed.");
        var full = Path.GetFullPath(Path.IsPathFullyQualified(path)
            ? path : Path.Combine(root, path));
        var relative = Path.GetRelativePath(root, full);
        if (relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            Path.IsPathFullyQualified(relative))
            throw new UnauthorizedAccessException("File operation is outside the isolated workspace.");

        // Reject links and Windows reparse points anywhere in the path, including
        // intermediate directories. Do not trust a lexically in-workspace path.
        var cursor = root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
                continue;
            cursor = Path.Combine(cursor, part);
            var info = Directory.Exists(cursor)
                ? (FileSystemInfo)new DirectoryInfo(cursor)
                : new FileInfo(cursor);
            if (info.LinkTarget is not null)
                throw new UnauthorizedAccessException("Symbolic links are not permitted in isolated File Access.");
            try
            {
                if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException("Filesystem aliases are not permitted in isolated File Access.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static string ResolvePhysicalDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        if (directory.Parent is not { } parent)
            return directory.FullName;
        // Resolve ancestors before the leaf; a link above the approved root can otherwise
        // redirect the whole store. Existing system aliases (e.g. /var on macOS) are fine.
        var physical = new DirectoryInfo(Path.Combine(ResolvePhysicalDirectory(parent.FullName), directory.Name));
        return physical.ResolveLinkTarget(returnFinalTarget: true) is { } target
            ? ResolvePhysicalDirectory(target.FullName) : physical.FullName;
    }

    public static string ValidateWorkspace(string? workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace))
            throw new InvalidOperationException("A workspace directory is required for File Access.");
        var normalized = Path.GetFullPath(workspace);
        if (!Directory.Exists(normalized))
            throw new InvalidOperationException($"Workspace directory does not exist: {normalized}");
        return normalized;
    }
}
#pragma warning restore MAAI001
