using System.Globalization;
using System.Text.RegularExpressions;
using Sofaro.Core;
using Sofaro.Integrations.Local;

namespace Sofaro.Integrations.Achievements;

// What the files in a game folder say about its Steam version. SettingsFolders hold the list of achievements,
// SaveFolders are places the game names for its progress, SavesName is its own name for "GSE Saves".
public sealed record LocalApp(string? Id, string[] SettingsFolders, string[] SaveFolders, string? SavesName = null, string? Problem = null);

// Finds the Steam app id of a game that does not run through Steam. It is also the way to its cover and its facts.
public static partial class LocalAppId
{
    private const int Deepest = 4, DeepestLibrary = 8, MostFolders = 2000;
    private const string Settings = "steam_settings";

    // The example app of Valve. Some games name it as a stand-in, no game is it.
    private const uint Example = 480;

    // For a game of the library. All places the player joined are the same game, also one inside the folder of the other.
    public static LocalApp Find(string folder, LibrarySnapshot library, string game, CancellationToken stop)
    {
        var resolve = library.Resolver();
        game = resolve(game);
        return Find(folder, library.Installations.Where(i => i.Source != LibrarySources.Emulated && i.Folder.Length > 0 && resolve(i.GameId) != game).Select(i => i.Folder), stop);
    }

    // OtherGames are the folders of all other games in the library. A folder that holds one of them is no game of its own,
    // and an id from it would belong to any of them.
    public static LocalApp Find(string folder, IEnumerable<string> otherGames, CancellationToken stop)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (HoldsOthers(folder, otherGames)) return new(null, [], [], Problem: "The folder holds other games, so it was not searched for achievements.");
        List<(int Rank, int Depth, string Id)> ids = [];
        List<string> settings = [], saves = [];
        string? savesName = null;
        foreach (var (inner, depth) in Folders(folder, Deepest, stop))
        {
            bool isSettings = Named(inner, Settings);
            if (isSettings) settings.Add(inner);
            foreach (var file in Files(inner))
            {
                // The order the writers themselves follow: steam_settings first, a loose steam_appid.txt last.
                switch (Path.GetFileName(file).ToLowerInvariant())
                {
                    case "steam_appid.txt": Add(isSettings ? 0 : 2, Text(file)?.Trim().Split('\n')[0]); break;
                    case "steam_emu.ini" or "cream_api.ini" or "onlinefix.ini":
                        if (Text(file) is { } text && Ini.Parse(text) is var ini) Add(1, ini.Value("RealAppId") ?? ini.Value("AppId"));
                        break;
                    case "local_save.txt": Save(inner, Text(file)?.Trim().Split('\n')[0]); break;
                    case "configs.user.ini" when isSettings && Text(file) is { } user:
                        var names = Ini.Parse(user).Sections.Where(s => s.Name.Equals("user::saves", StringComparison.OrdinalIgnoreCase)).ToArray();
                        // Relative to the library, which lies beside steam_settings.
                        Save(Path.GetDirectoryName(inner)!, names.Select(s => s["local_save_path"]).FirstOrDefault(v => v != null));
                        var name = names.Select(s => s["saves_folder_name"]).FirstOrDefault(v => v != null);
                        if (!string.IsNullOrEmpty(name) && name is not ("." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0) savesName ??= name;
                        break;
                }
            }

            void Add(int rank, string? text)
            {
                if (uint.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id is not (0 or Example))
                    ids.Add((rank, depth, id.ToString(CultureInfo.InvariantCulture)));
            }
        }
        // The most certain file wins, then the one closest to the top. Two answers of the same kind are none.
        var best = ids.GroupBy(found => (found.Rank, found.Depth)).MinBy(group => group.Key)?.Select(found => found.Id).Distinct().ToArray() ?? [];
        return best.Length > 1 ? new(null, [], [], Problem: "The files of the game name different Steam ids.")
            : new(best.FirstOrDefault(), [.. settings], [.. saves.Distinct()], savesName);

        void Save(string from, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(Path.Combine(from, path.Trim()));
                // A path into the network could hold up everything, unless the game itself lies there.
                if (!full.StartsWith(@"\\") || folder.StartsWith(@"\\")) saves.Add(full);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { }
        }
    }

    internal static bool HoldsOthers(string folder, IEnumerable<string> otherGames)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return Path.GetPathRoot(folder) == folder || GameFolders.IsCollection(folder) || otherGames.Any(other => other.Length > 0 &&
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(other)).StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    // From the top down and sorted, so the same folder always gives the same answer. What cannot be opened is left out.
    // The libraries of Unity and Unreal lie deeper than anything else, and steam_settings lies beside them. Only these ways go on.
    [GeneratedRegex(@"_Data\\Plugins(\\|$)|\\Engine\\Binaries(\\ThirdParty(\\Steamworks(\\.*)?)?)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Libraries();

    internal static IEnumerable<(string Folder, int Depth)> Folders(string folder, int deepest, CancellationToken stop)
    {
        var open = new Queue<(string Folder, int Depth)>([(folder, 0)]);
        for (int seen = 0; seen < MostFolders && open.TryDequeue(out var next); seen++)
        {
            stop.ThrowIfCancellationRequested();
            yield return next;
            if (next.Depth >= DeepestLibrary) continue;
            DirectoryInfo[] inners;
            try
            {
                // A link can lead back up or into another game.
                inners = [.. new DirectoryInfo(next.Folder).GetDirectories().Where(inner => inner.LinkTarget == null)];
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (var inner in inners.Where(inner => next.Depth < deepest || Libraries().IsMatch(inner.FullName.Replace('/', '\\')))
                .OrderBy(inner => inner.Name, StringComparer.OrdinalIgnoreCase)) open.Enqueue((inner.FullName, next.Depth + 1));
        }
    }

    private static string[] Files(string folder)
    {
        try { return Directory.GetFiles(folder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? Text(string file)
    {
        try { return SmallFile.Text(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    private static bool Named(string folder, string name) => Path.GetFileName(folder).Equals(name, StringComparison.OrdinalIgnoreCase);
}
