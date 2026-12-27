using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace Sofaro.Platform.Windows;

// Where the launchers of Epic, GOG and the Xbox app keep what they know. Only read.
[SupportedOSPlatform("windows")]
public static class StoreFolders
{
    private const string GogKey = @"SOFTWARE\GOG.com\Games";

    // Program is what Windows would open an address of the launcher with. Null without a launcher.
    public static (string Shared, string Own, string? Program) Epic()
    {
        string shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic"),
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // The new launcher first: it replaces the old one, and Windows can still name that.
        var newer = Path.Combine(local, "Epic Games", "Launcher", "EpicGamesLauncher.exe");
        return (shared, Path.Combine(local, "com.epicgames.eglv2"), File.Exists(newer) ? newer : Handler() ?? Usual());
    }

    private static string? Handler()
    {
        try { return Registry.GetValue(@"HKEY_CLASSES_ROOT\com.epicgames.launcher\shell\open\command", null, null) is string command ? Program(command) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    // The program of a command line such as "C:\Epic Games\Launcher.exe" %1.
    public static string? Program(string command)
    {
        command = command.Trim();
        var program = command.StartsWith('"') ? command[1..].Split('"')[0]
            : command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) is >= 0 and var end ? command[..(end + 4)] : command;
        return Path.IsPathFullyQualified(program) && program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(program) ? program : null;
    }

    private static string? Usual() => new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
        .SelectMany(folder => new[] { "Win32", "Win64" }.Select(kind => Path.Combine(Environment.GetFolderPath(folder), "Epic Games", "Launcher", "Portal", "Binaries", kind, "EpicGamesLauncher.exe")))
        .FirstOrDefault(File.Exists);

    // Null when Windows does not let us read them. The installers have always written into the part for 32 bits.
    public static (string Id, string? Name, string? Folder, string? Program, string? Arguments, string? DependsOn)[]? Gog()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            using var games = machine.OpenSubKey(GogKey);
            if (games == null) return [];
            List<(string, string?, string?, string?, string?, string?)> all = [];
            foreach (var id in games.GetSubKeyNames())
            {
                using var game = games.OpenSubKey(id);
                string? Value(string name) => game?.GetValue(name) as string;
                all.Add((id, Value("gameName"), Value("path"), Value("exe"), Value("launchParam"), Value("dependsOn")));
            }
            return [.. all];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    private const string XboxKey = @"SOFTWARE\Microsoft\GamingServices\GameConfig", Packages = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    // Games of the Xbox app and the Microsoft Store: what the Gaming Services of Microsoft know about them, and only those that Windows lists for this
    // user. Empty without the Gaming Services, null when Windows does not let us read them. One damaged entry leaves out only itself.
    public static (string Package, string? Title, string? Folder, (string Program, string? AppId)[] Programs)[]? Xbox()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var games = machine.OpenSubKey(XboxKey);
            using var mine = Registry.CurrentUser.OpenSubKey(Packages);
            if (games == null || mine == null) return [];
            List<(string, string?, string?, (string, string?)[])> all = [];
            foreach (var name in games.GetSubKeyNames())
            {
                // Entries of games that are gone can stay in both lists, so whoever takes them has to look for the folder too.
                using var package = mine.OpenSubKey(name);
                using var game = package == null ? null : games.OpenSubKey(name);
                if (game == null) continue;
                using var shown = game.OpenSubKey("ShellVisuals");
                using var programs = game.OpenSubKey("Executable");
                List<(string, string?)> starts = [];
                foreach (var number in programs?.GetSubKeyNames().Order(StringComparer.Ordinal) ?? Enumerable.Empty<string>())
                {
                    using var one = programs!.OpenSubKey(number);
                    // Some leave tools for their makers in it, and programs for the console.
                    if (one?.GetValue("Name") is not string { Length: > 0 } program || one.GetValue("IsDevOnly") is int and not 0 || one.GetValue("TargetDeviceFamily") is string device && !device.Equals("PC", StringComparison.OrdinalIgnoreCase)) continue;
                    starts.Add((program, one.GetValue("Id") as string));
                }
                all.Add((name, shown?.GetValue("DefaultDisplayName") as string ?? package!.GetValue("DisplayName") as string, package!.GetValue("PackageRootFolder") as string, [.. starts]));
            }
            return [.. all];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }
}
