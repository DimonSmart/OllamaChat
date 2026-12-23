using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace ChatClient.Api.Services;

internal static class PluginPackageFiles
{
    private const long MaximumExpandedBytes = 512L * 1024 * 1024;
    private const int MaximumEntries = 20_000;

    public static void CheckNoLinks(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        int count = 0;
        while (pending.TryPop(out var path))
        {
            if (++count > MaximumEntries)
                throw new InvalidDataException("Package has too many filesystem entries.");
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Package contains a filesystem link: {path}");
            if ((attributes & FileAttributes.Directory) != 0)
                foreach (var child in Directory.EnumerateFileSystemEntries(path))
                    pending.Push(child);
        }
    }

    public static void ExtractGitHubArchive(Stream zipStream, string destination, CancellationToken cancellationToken)
    {
        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > MaximumEntries)
            throw new InvalidDataException("Repository archive has too many entries.");
        string? archiveRoot = null;
        long bytes = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = entry.FullName.EndsWith('/');
            var parts = entry.FullName.TrimEnd('/').Split('/');
            if (parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." ||
                p.Contains('\\') || p.Contains(':') || p.EndsWith('.') || p.EndsWith(' ') ||
                p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException("Repository archive contains an unsafe path.");
            archiveRoot ??= parts[0];
            if (archiveRoot != parts[0] || (parts.Length == 1 && !directory))
                throw new InvalidDataException("Repository archive must have one enclosing directory.");
            if (parts.Length == 1)
                continue;
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType is not (0 or 0x8000 or 0x4000) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Repository archive contains a link or unsupported filesystem entry.");
            var relative = string.Join('/', parts.Skip(1));
            if (!seen.Add(relative))
                throw new InvalidDataException("Repository archive contains duplicate paths.");
            var target = Path.Combine(destination, Path.Combine(parts.Skip(1).ToArray()));
            if (directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            if (entry.Length < 0 || entry.Length > MaximumExpandedBytes - bytes)
                throw new InvalidDataException("Repository archive exceeds the expanded size limit.");
            bytes += entry.Length;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = File.Open(target, FileMode.CreateNew);
            var buffer = new byte[81920];
            long copied = 0;
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                copied += read;
                if (copied > entry.Length)
                    throw new InvalidDataException("Repository archive contains an invalid entry length.");
                output.Write(buffer, 0, read);
            }
            if (copied != entry.Length)
                throw new InvalidDataException("Repository archive contains an invalid entry length.");
        }
    }

    public static string CopyAndHash(string source, string destination, CancellationToken cancellationToken)
    {
        CheckNoLinks(source);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                     .OrderBy(f => Path.GetRelativePath(source, f), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
            var target = Path.Combine(destination, relative);
            File.Copy(file, target);
            hash.AppendData(Encoding.UTF8.GetBytes(relative + "\0"));
            using var input = File.OpenRead(target);
            hash.AppendData(SHA256.HashData(input));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
