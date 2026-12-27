using Sofaro.Core;
using Sofaro.Integrations.Emulation;
using Sofaro.Integrations.Local;
using Sofaro.Integrations.Steam;
using Sofaro.Integrations.Stores;

namespace Sofaro.Integrations.Watch;

/// <summary>Where new games can appear on this PC. Asked for again and again, because a folder for games can be made at any time.
/// Real gives the true path of a folder behind links. Leaves says that the player can take this drive away.</summary>
public static class WatchedPlaces
{
    public static WatchedFolder[] Of(string[] drives, EmulationData emulation, SteamPlace? steam, EpicPlace? epic, Func<string, string> real, Func<string, bool> leaves, string[]? own = null)
    {
        // Recompilations lie between the other games, and in folders of their own that only a search knows.
        List<WatchedFolder> all = [.. GameFolders.Find(drives, own, folder => EmulationFolders.IsConsole(emulation, folder)).Folders.SelectMany(root => new WatchedFolder[] { new(LibrarySources.Local, root.Folder), new(LibrarySources.Recomp, root.Folder) })];
        foreach (var games in EmulationFolders.Games(emulation, drives, own).Folders)
        {
            // A new console, and what comes into each one.
            all.Add(new(LibrarySources.Emulated, games, Deep: false));
            try { all.AddRange(Directory.GetDirectories(games).Where(console => emulation.System(Path.GetFileName(console)) != null).Select(console => new WatchedFolder(LibrarySources.Emulated, console))); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        // The lists of the launchers. A new library of Steam stands in the last one.
        if (steam != null)
        {
            all.AddRange(SteamGames.Folders(steam).Select(apps => new WatchedFolder(LibrarySources.Steam, apps, Deep: false, "appmanifest_*.acf")));
            all.Add(new(LibrarySources.Steam, Path.Combine(steam.Folder, "steamapps"), Deep: false, "libraryfolders.vdf"));
        }
        if (epic != null)
        {
            all.Add(new(LibrarySources.Epic, Path.Combine(epic.Shared, "EpicGamesLauncher", "Data", "Manifests"), Deep: false, "*.item"));
            all.Add(new(LibrarySources.Epic, Path.Combine(epic.Shared, "EpicOnlineServicesShared", "InstallHelper", "InstalledItems"), Deep: false, "*.egi"));
            all.Add(new(LibrarySources.Epic, Path.Combine(epic.Shared, "UnrealEngineLauncher"), Deep: false, "LauncherInstalled.dat"));
            all.Add(new(LibrarySources.Epic, epic.Own, Deep: false, "installations.jsonl"));
            // The names of the games can come after the games.
            all.Add(new(LibrarySources.Epic, Path.GetDirectoryName(EpicGames.NewNames(epic))!, Deep: false, Path.GetFileName(EpicGames.NewNames(epic))));
            all.Add(new(LibrarySources.Epic, Path.GetDirectoryName(EpicGames.OldNames(epic))!, Deep: false, Path.GetFileName(EpicGames.OldNames(epic))));
        }
        // The folder itself can lie on another drive than the link to it. A drive that can leave is only read, never held.
        return [.. all.Select(folder => (Folder: folder, Real: real(folder.Path))).Select(one => one.Folder with { Hold = !leaves(one.Real), Top = Top(one.Real, drives) ?? Top(one.Real, [Path.GetPathRoot(one.Real) ?? ""]) })];
    }

    // They find games in the same folders. So they always search together, in the order of GameLibrary.Sources: the first one names a game, and
    // the search of the folders knows nothing but the name of its program. What lies in one folder is joined after such a round (FolderJoins).
    private static readonly string[] InFolders = [LibrarySources.Epic, LibrarySources.Gog, LibrarySources.Xbox, LibrarySources.Recomp, LibrarySources.Local];
    public static string[] Together(string[] due) => due.Any(InFolders.Contains) ? [.. due.Union(InFolders).Order(StringComparer.Ordinal)] : due;

    // Folders of Windows and of the player. Far too much happens in them to be told of all of it.
    private static readonly string[] Busy = ["Users", "Windows", "ProgramData", "Program Files", "Program Files (x86)"];

    // The folder that lies directly on the drive. Whoever holds only that one keeps nobody from renaming what is in it, or itself.
    private static string? Top(string folder, string[] drives) => drives.Where(drive => drive.Length > 0).Select(drive => Path.GetRelativePath(drive, folder) is var below && !Path.IsPathRooted(below) &&
        below is not "." && !below.StartsWith("..", StringComparison.Ordinal) && below.Split('\\', '/')[0] is var first && !Busy.Contains(first, StringComparer.OrdinalIgnoreCase) ? Path.Combine(drive, first) : null).FirstOrDefault(top => top != null);
}
