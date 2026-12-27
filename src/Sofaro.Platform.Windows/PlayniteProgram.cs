using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Sofaro.Platform.Windows;

// Only for taking over data from Playnite: where it is installed, and whether it is closed.
public static class PlayniteProgram
{
    private const string Installed = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public static bool Closed()
    {
        foreach (var name in new[] { "Playnite.DesktopApp", "Playnite.FullscreenApp" })
        {
            var running = Process.GetProcessesByName(name);
            foreach (var process in running) process.Dispose();
            if (running.Length > 0) return false;
        }
        return true;
    }

    // Null when it is not installed where anybody would look. A portable one that is not registered is not found.
    [SupportedOSPlatform("windows")]
    public static string? Folder()
    {
        try
        {
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var all = root.OpenSubKey(Installed);
                foreach (var name in all?.GetSubKeyNames() ?? [])
                {
                    if (!name.StartsWith("Playnite", StringComparison.OrdinalIgnoreCase)) continue;
                    using var entry = all!.OpenSubKey(name);
                    if (entry?.GetValue("InstallLocation") is string { Length: > 0 } path && Directory.Exists(path)) return path;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        var usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Playnite");
        return Directory.Exists(usual) ? usual : null;
    }
}
