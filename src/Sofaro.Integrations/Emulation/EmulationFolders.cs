namespace Sofaro.Integrations.Emulation;

// Problem says which drive or folder could not be read.
public sealed record FoundFolders(string[] Folders, string? Problem = null);

// Finds the folders with emulated games and with emulators, without asking.
public static class EmulationFolders
{
    private const int Deepest = 3; // Drive, "Lumen", "Games", "Emulation"

    // A folder counts when its name fits and a console folder lies in it, or a game that says itself for which console it is.
    // So "Emulation" with only emulators and BIOS files does not.
    // Own: folders that the player has named, whatever they are called.
    public static FoundFolders Games(EmulationData data, IEnumerable<string> drives, IEnumerable<string>? own = null)
    {
        var found = Search(data, drives, data.GameFolders, folder => HasGames(data, folder));
        List<string> all = [.. found.Folders], problems = found.Problem == null ? [] : [found.Problem];
        foreach (var folder in own ?? [])
            try { if (HasGames(data, folder) && !all.Contains(folder, StringComparer.OrdinalIgnoreCase)) all.Add(folder); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problems.Add($"{folder} could not be read."); }
        return new([.. all], problems.Count == 0 ? null : string.Join(" ", problems));
    }

    private static bool HasGames(EmulationData data, string folder) => HasConsoles(data, folder) || LooseGames.Any(data, folder);

    private static bool HasConsoles(EmulationData data, string folder) => Directory.GetDirectories(folder).Any(inner => data.System(Path.GetFileName(inner)) != null);

    public static bool IsConsole(EmulationData data, string folder) => data.System(Path.GetFileName(folder)) != null;

    // Places where each sub folder can be an emulator. The drives themselves come last: "C:\RetroArch-Win64".
    public static FoundFolders Emulators(EmulationData data, IEnumerable<string> drives)
    {
        var all = drives.ToArray();
        var named = Search(data, all, data.EmulatorFolders, _ => true);
        return named with { Folders = [.. named.Folders, .. all] };
    }

    private static FoundFolders Search(EmulationData data, IEnumerable<string> drives, string[] names, Func<string, bool> fits)
    {
        List<string> found = [], problems = [];
        foreach (var drive in drives) Look(drive, 0);
        return new([.. found], problems.Count == 0 ? null : string.Join(" ", problems));

        void Look(string folder, int depth)
        {
            string[] folders = [];
            Try(folder, () => folders = [.. Directory.GetDirectories(folder).Order(StringComparer.OrdinalIgnoreCase)]);
            foreach (var inner in folders)
            {
                if (Named(inner, names)) Try(inner, () => { if (fits(inner)) found.Add(inner); });
                if (depth + 1 < Deepest && Named(inner, data.Collections)) Look(inner, depth + 1);
            }
        }

        // One folder that cannot be read must not hide the others.
        void Try(string folder, Action look)
        {
            try { look(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problems.Add($"{folder} could not be read."); }
        }
    }

    private static bool Named(string folder, string[] names) => names.Contains(Path.GetFileName(folder), StringComparer.OrdinalIgnoreCase);
}
