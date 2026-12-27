using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Sofaro.Platform.Windows;

public static class SteamFolder
{
    // Null when Steam is not installed. The first key is the user's own, the second one is written by the installer.
    [SupportedOSPlatform("windows")]
    public static (string Folder, string Program)? Find()
    {
        foreach (var (key, name) in new[] {
            (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            (@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") })
        {
            if (Registry.GetValue(key, name, null) is not string { Length: > 0 } path || !Path.IsPathFullyQualified(path)) continue;
            path = Path.GetFullPath(path); // Steam writes it with forward slashes.
            var program = Path.Combine(path, "steam.exe");
            if (File.Exists(program)) return (path, program);
        }
        return null;
    }
}
