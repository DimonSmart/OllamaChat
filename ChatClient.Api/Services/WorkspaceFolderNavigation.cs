using System.Diagnostics;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace ChatClient.Api.Services;

/// <summary>Desktop actions target the application host, never a browser-provided filesystem path.</summary>
public static class WorkspaceFolderNavigation
{
    public static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return null;
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    public static bool CanOpenHostFolder(Uri origin, IServer server) =>
        CanOpenHostFolder(origin, server.Features.Get<IServerAddressesFeature>()?.Addresses ?? Array.Empty<string>(),
            Environment.UserInteractive && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ||
                OperatingSystem.IsLinux() && (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) ||
                    !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))));

    internal static bool CanOpenHostFolder(Uri origin, IEnumerable<string> serverAddresses, bool desktopAvailable)
    {
        // Do not launch an application on a remotely served host. Even on
        // loopback the action is explicitly labeled as opening on the host.
        var addresses = serverAddresses.ToArray();
        return desktopAvailable && origin.IsLoopback && addresses.Length > 0 &&
            addresses.All(address => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsLoopback);
    }

    public static void OpenHostFolder(string path, Uri origin, IServer server)
    {
        if (!CanOpenHostFolder(origin, server))
            throw new InvalidOperationException("The desktop is not available on this host. Copy the workspace path instead.");
        var directory = NormalizePath(path);
        if (directory is null || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("The workspace folder no longer exists on this host.");

        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        else
        {
            var info = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open")
            {
                UseShellExecute = false
            };
            info.ArgumentList.Add(directory);
            using var process = Process.Start(info);
        }
    }
}
