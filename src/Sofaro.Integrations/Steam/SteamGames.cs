using System.Globalization;
using System.Text.RegularExpressions;
using Sofaro.Core;

namespace Sofaro.Integrations.Steam;

// Folder is where Steam is installed, Program is what starts it.
public sealed record SteamPlace(string Folder, string Program);

// The installed Steam games, from the files Steam keeps in its libraries. Works offline and with Steam closed.
// The rules which entries count follow Playnite's Steam plugin (MIT); the code is our own.
// Known are the games already stored that are not missing, with their folders.
public sealed partial class SteamGames(Func<SteamPlace?> find, Func<(string Id, string Folder)[]>? known = null) : IGameSource
{
    public string Name => LibrarySources.Steam;

    // Shared files of other games ("Steamworks Common Redistributables"), listed like a game.
    private const string SharedFiles = "228980";
    [Flags] private enum Flags { Uninstalled = 1, Installed = 4, Uninstalling = 2048 }

    public SourceResult Read(CancellationToken stop)
    {
        var games = new Dictionary<string, FoundGame>();
        List<string> problems = [];
        // No Steam on this PC is nothing to report. Its drive can be away, and the drives of its games too.
        if (find() is not { } steam || !Directory.Exists(steam.Folder))
        {
            Away();
            return Result(false);
        }
        try
        {
            foreach (var library in Libraries(steam.Folder, problems))
            {
                if (stop.IsCancellationRequested) return Result(false);
                try { ReadLibrary(library, steam, games, problems, stop); }
                // Nobody knows what is in it. The other libraries still count.
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problems.Add($"The Steam library {library.Folder} could not be read."); }
            }
            // Steam's list can be behind. A game whose drive is away is not gone, whatever the list says.
            Away();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problems.Add($"Steam could not be read completely: {error.Message}");
        }
        return Result(problems.Count == 0 && !stop.IsCancellationRequested);

        void Away()
        {
            foreach (var (id, folder) in known?.Invoke() ?? [])
                if (!games.ContainsKey(id) && Path.GetPathRoot(folder) is { Length: > 0 } drive && !Directory.Exists(drive))
                    games[id] = new(LibrarySources.Steam, id, "", "", InstallState.Offline);
        }

        SourceResult Result(bool complete) => new(LibrarySources.Steam, complete, [.. games.Values],
            problems.Count == 0 ? null : string.Join(" ", problems));
    }

    // Where Steam writes down what is installed, for whoever wants to know when that changes.
    public static string[] Folders(SteamPlace steam)
    {
        try { return [.. Libraries(steam.Folder, []).Select(library => Path.Combine(library.Folder, "steamapps"))]; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    // Apps are the ids Steam lists for this library. They name its games also while its drive is missing.
    private sealed record Library(string Folder, string[]? Apps);

    private static List<Library> Libraries(string steam, List<string> problems)
    {
        List<Library> found = [];
        var file = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(file))
        {
            try
            {
                var root = Vdf.Read(file)["libraryfolders"] ?? throw new InvalidDataException("No list of libraries");
                // Old versions named only further libraries, beside two values of their own. Without any of it this is no list.
                if (root.Children.Count == 0 || root.Children.All(child => !int.TryParse(child.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _)) &&
                    root["TimeNextStatsReport"] == null && root["ContentStatsID"] == null) throw new InvalidDataException("No library in the list");
                foreach (var (key, node) in root.Children)
                {
                    // Older versions wrote the path directly, next to other values.
                    if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
                    if ((node.Value ?? node["path"]?.Value) is not { Length: > 0 } path || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(path))
                    {
                        // The others still count, but nobody knows what was in this one.
                        problems.Add($"Library {key} in Steam's list has no usable path.");
                        continue;
                    }
                    Add(path, node["apps"]?.Children.Select(app => app.Key).ToArray());
                }
            }
            catch (InvalidDataException) { problems.Add("Steam's list of libraries is damaged."); }
        }
        // Without the list nobody knows whether there are more libraries, so no game may count as gone.
        else problems.Add("Steam's list of libraries was not found.");
        Add(steam, null);
        return found;

        void Add(string path, string[]? apps)
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!found.Any(l => string.Equals(l.Folder, path, StringComparison.OrdinalIgnoreCase))) found.Add(new(path, apps));
        }
    }

    private static void ReadLibrary(Library library, SteamPlace steam, Dictionary<string, FoundGame> games,
        List<string> problems, CancellationToken stop)
    {
        var apps = Path.Combine(library.Folder, "steamapps");
        if (!There(apps))
        {
            // The drive is there and the library is not: its games are gone. Otherwise only the drive is missing.
            bool drive = Directory.Exists(Path.GetPathRoot(library.Folder));
            if (library.Apps == null) problems.Add($"The Steam library {library.Folder} was not found.");
            foreach (var id in library.Apps ?? [])
                if (AppId(id) is { } known) Add(new(LibrarySources.Steam, known, "", "", drive ? InstallState.Missing : InstallState.Offline));
            return;
        }
        foreach (var file in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
        {
            if (stop.IsCancellationRequested) return;
            // Windows also matches longer endings, like the temporary files Steam writes.
            if (!file.EndsWith(".acf", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (ReadGame(file, apps, steam) is { } game) Add(game);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                problems.Add($"{Path.GetFileName(file)} could not be read.");
            }
        }

        // The same game in two libraries: the one that can start counts.
        void Add(FoundGame game)
        {
            if (!games.TryGetValue(game.SourceKey, out var other) || game.State < other.State) games[game.SourceKey] = game;
        }
    }

    // False only when it is certain. No permission or a disk that does not answer is an exception, and no game counts as gone.
    private static bool There(string folder)
    {
        try { return (File.GetAttributes(folder) & FileAttributes.Directory) != 0; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static FoundGame? ReadGame(string file, string apps, SteamPlace steam)
    {
        var app = Vdf.Read(file)["AppState"] ?? throw new InvalidDataException("Not a game");
        var id = AppId(app["appid"]?.Value) ?? throw new InvalidDataException("No id");
        if (id == SharedFiles) return null;
        // Windows leaves dots and spaces at the end away: "R.U.S.E." lies in "R.U.S.E". That also ends "..".
        var name = app["installdir"]?.Value?.TrimEnd('.', ' ');
        // A plain folder name. Anything else could lead out of the library.
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("No folder");
        if (!int.TryParse(app["StateFlags"]?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            throw new InvalidDataException("No state");
        var flags = (Flags)value;
        var folder = Path.Combine(apps, "common", name);
        bool there = There(folder);
        if (!there && There(Path.Combine(apps, "music", name))) return null; // a soundtrack
        var state = (flags & (Flags.Uninstalled | Flags.Uninstalling)) != 0 ? InstallState.Missing
            : (flags & Flags.Installed) == 0 ? InstallState.Partial
            : there ? InstallState.Ready : InstallState.Missing;
        var title = Clean(app["name"]?.Value) ?? Clean(app["UserConfig"]?["name"]?.Value) ?? name;
        // This way of starting is proven with the tracker. The game is recognised by its folder.
        return new(LibrarySources.Steam, id, title, folder, state,
            new FoundLaunch(steam.Program, [SteamLink.To($"{id}")], ViaLauncher: true), "PC");
    }

    private static string? AppId(string? text) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id != 0
            ? id.ToString(CultureInfo.InvariantCulture) : null;

    internal static string? Clean(string? title)
    {
        title = Spaces().Replace(Marks().Replace(title ?? "", ""), " ").Trim();
        return title.Length == 0 ? null : title;
    }

    [GeneratedRegex("[™®©]")] private static partial Regex Marks();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
