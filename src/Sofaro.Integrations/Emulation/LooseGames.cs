namespace Sofaro.Integrations.Emulation;

/// <summary>Games that lie in no folder of a console: beside those folders, or in one with a name of its own. Only a file that says itself for which console it is counts.</summary>
internal static class LooseGames
{
    // What lies beside games most of the time, and holds copies or parts of them. In small letters and without spaces.
    private static readonly HashSet<string> Others = new(StringComparer.Ordinal)
    {
        "bios", "firmware", "system", "keys", "saves", "save", "savestates", "states", "spielstande", "spielstände", "screenshots", "backup", "backups", "sicherung", "sicherungen", "old", "alt", "archiv", "archive",
        "emulators", "emulatoren", "emulator", "tools", "werkzeuge", "cheats", "patches", "shaders", "textures", "covers", "boxart", "media", "images", "bilder", "videos", "manuals", "handbucher", "handbücher",
        "music", "musik", "models", "modelle", "temp", "tmp", "download", "downloads", "config", "configs", "duplicates", "duplikate", "trash", "incomplete"
    };

    /// <summary>The files directly in a folder of games and in its folders with other names, one step down. The folder of a program is none: some PC games bring old games along.</summary>
    public static IEnumerable<(FileInfo File, string Below)> Files(EmulationData data, string root)
    {
        foreach (var file in In(data, new(root))) yield return (file, "");
        foreach (var folder in new DirectoryInfo(root).GetDirectories().OrderBy(one => one.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (data.System(folder.Name) != null || EmulatedGames.IsForeign(folder) || Others.Contains(Local.GameTitle.Plain(folder.Name)) || data.EmulatorFolders.Contains(folder.Name, StringComparer.OrdinalIgnoreCase)) continue;
            FileInfo[] files;
            try { files = folder.GetFiles("*.exe").Length > 0 ? [] : [.. In(data, folder)]; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files) yield return (file, folder.Name);
        }
    }

    // A folder that somebody named as one of games, without a folder for a console in it. A few files are enough to know.
    public static bool Any(EmulationData data, string root) => Files(data, root).Take(40).Any(one => SeenConsoles.Glance(one.File) != null);

    private static IEnumerable<FileInfo> In(EmulationData data, DirectoryInfo folder) =>
        folder.GetFiles().Where(file => file.Name[0] != '.' && file.Length > 0 && EmulationData.Extension(file.Name) is var ending && (ending == "zip" || data.IsEnding(ending))).OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase);
}
