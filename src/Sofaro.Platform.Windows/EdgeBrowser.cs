using System.Runtime.Versioning;
using Microsoft.Win32;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// The browser that comes with Windows. It can be missing, or be replaced by its own update in this moment.
[SupportedOSPlatform("windows")]
public static class EdgeBrowser
{
    // Null when it is not there. Reads the disk, so not on the thread of the screen.
    public static string? Find()
    {
        try
        {
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var entry = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + WebApps.Browser);
                if (entry?.GetValue(null) is string { Length: > 0 } path && Path.IsPathFullyQualified(path = path.Trim('"')) && IsEdge(path)) return path;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .Select(folder => Path.Combine(Environment.GetFolderPath(folder), "Microsoft", "Edge", "Application", WebApps.Browser)).FirstOrDefault(IsEdge);
    }

    // Before the first start of an app. Without this the browser signs in by itself with the account of Windows, and the player was not asked.
    // What the browser has written later stays as it is.
    public static void Prepare(string folder)
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "Default")).FullName, "Preferences");
        if (!File.Exists(file)) File.WriteAllText(file, """{"signin":{"allowed":false,"allowed_on_next_startup":false}}""");
    }

    private static bool IsEdge(string path) => string.Equals(Path.GetFileName(path), WebApps.Browser, StringComparison.OrdinalIgnoreCase) && File.Exists(path);
}
