namespace Sofaro.Integrations.Local;

// Skip: folders in it that hold no PC game.
public sealed record GameRoot(string Folder, string Console, string[]? Skip = null);

// Problems name what could not be searched. Then a game that was not found is not gone.
public sealed record GameRoots(GameRoot[] Folders, string[] Problems);

// Finds the folders that hold games, without asking. Every sub folder of a root is one game.
public static class GameFolders
{
    public const string Pc = "PC", Recompilation = "Recompilation";

    private static readonly string[] Roots = ["Games", "Spiele", "PC Games", "PC Spiele", "GOG Games", "Epic Games", "Recompilations", "Recompilationen", "Recomps"];

    // Emulated games have their own source. Emulators and ROM folders are full of programs that are no PC games.
    private static readonly string[] Others = ["Emulated Games", "Emulierte Spiele", "Emulation", "Emulators", "Emulatoren", "ROMs", "BIOS",
        "Steam", "SteamLibrary", "steamapps", "XboxGames", "WindowsApps",
        // Beside the games of Epic.
        "Launcher", "DirectXRedist"];

    // Drives are the roots to look at, normally every fixed drive.
    // Own: folders that the player has named, whatever they are called. One that is not there right now is a problem, so its games are not gone.
    // Old: whether a folder has the name of a console. One folder of the player can hold both, and nothing of it may be taken for gone because of that.
    public static GameRoots Find(IEnumerable<string> drives, IEnumerable<string>? own = null, Func<string, bool>? old = null)
    {
        List<GameRoot> found = [];
        List<string> problems = [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in drives)
            foreach (var folder in Subfolders(drive).Where(folder => Named(folder, Roots))) Add(folder);
        foreach (var folder in own ?? []) Add(folder, old);
        return new([.. found], [.. problems.Distinct()]);

        void Add(string folder, Func<string, bool>? skip = null)
        {
            // A link can lead back up. Every place counts once, by its real path.
            if (!seen.Add(Real(folder))) return;
            found.Add(new(folder, IsRecompilation(folder) ? Recompilation : Pc));
            if (skip != null && Subfolders(folder).Where(skip).ToArray() is { Length: > 0 } others) found[^1] = found[^1] with { Skip = others };
            // "Games\PC Spiele" is a collection inside a collection, not a game.
            foreach (var inner in Subfolders(folder).Where(IsCollection)) Add(inner);
        }

        static string Real(string folder)
        {
            try { return Path.TrimEndingDirectorySeparator(Directory.ResolveLinkTarget(folder, true)?.FullName ?? Path.GetFullPath(folder)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return folder; }
        }

        string[] Subfolders(string folder)
        {
            try { return Directory.GetDirectories(folder); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{folder} could not be read.");
                return [];
            }
        }
    }

    internal static bool IsCollection(string folder) => Named(folder, Roots);

    // Hidden folders, work folders of launchers, and everything that belongs to another source.
    internal static bool IsNoGame(string folder)
    {
        var name = Path.GetFileName(folder);
        return name.Length == 0 || name[0] is '.' or '_' || name.StartsWith("UE_", StringComparison.Ordinal) || Named(folder, Others) || IsCollection(folder) ||
            Directory.Exists(Path.Combine(folder, "steamapps")) || IsLauncher(folder) || IsWorkshop(folder);
    }

    // Quiver keeps its projects inside its own folder. They come from the source for recompilations.
    private static bool IsLauncher(string folder) =>
        File.Exists(Path.Combine(folder, "apps.json")) && Directory.Exists(Path.Combine(folder, "Apps"));

    // In here a launcher builds a port. What comes out needs the disc from that launcher, so by itself it does not start, and the launcher is the game.
    private static bool IsWorkshop(string folder) => File.Exists(Path.Combine(folder, "launcher-source.json")) && File.Exists(Path.Combine(folder, "CMakeLists.txt"));

    private static bool IsRecompilation(string folder) => Path.GetFileName(folder).StartsWith("Recomp", StringComparison.OrdinalIgnoreCase);

    private static bool Named(string folder, string[] names) => names.Contains(Path.GetFileName(folder), StringComparer.OrdinalIgnoreCase);
}
