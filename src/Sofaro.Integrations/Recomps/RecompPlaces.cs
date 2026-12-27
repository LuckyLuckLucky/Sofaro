namespace Sofaro.Integrations.Recomps;

// Looks for the launchers' lists, without asking. The folders of the system come in from outside.
public static class RecompPlaces
{
    // gameFolders are the folders GameFolders found: Quiver is portable and often lies between the games.
    public static RecompPlace[] Find(IEnumerable<string> gameFolders, string roaming, string local, string downloads)
    {
        List<string> quiver = [];
        foreach (var parent in gameFolders.Append(downloads)) quiver.AddRange(Subfolders(parent, "*"));
        foreach (var parent in new[] { local, roaming }) quiver.AddRange(Subfolders(parent, "Quiver*"));
        return [.. new RecompPlace[]
            {
                new(RecompLauncher.RecompLauncher, Path.Combine(roaming, "com.recomplauncher.app")),
                new(RecompLauncher.Longshot, Path.Combine(downloads, "LongshotLauncher-data")),
                new(RecompLauncher.Longshot, Path.Combine(local, "Longshot"))
            }
            // Other programs also have a file apps.json.
            .Concat(quiver.Where(folder => Directory.Exists(Path.Combine(folder, "Apps"))).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(folder => new RecompPlace(RecompLauncher.Quiver, folder)))
            .Where(place => File.Exists(Path.Combine(place.Folder, RecompLists.File(place.Launcher))))];
    }

    private static string[] Subfolders(string folder, string pattern)
    {
        // An unknown folder of the system is an empty text.
        if (folder.Length == 0) return [];
        try { return [.. Directory.GetDirectories(folder, pattern).Order(StringComparer.OrdinalIgnoreCase)]; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}
