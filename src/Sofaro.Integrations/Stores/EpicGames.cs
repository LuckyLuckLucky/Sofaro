using System.Text;
using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Steam;

namespace Sofaro.Integrations.Stores;

// Shared is "ProgramData\Epic", Own the folder of the new launcher in the profile of the user. Program starts a game by its address,
// null when no launcher is there any more. A new game that nothing can start is not shown.
public sealed record EpicPlace(string Shared, string Own, string? Program);

// The installed Epic games, from the files the launcher keeps. Works offline and with the launcher closed.
// Epic has changed these files twice, and a PC can hold all three kinds at once, so all are read. What counts as a game follows
// Playnite's Epic plugin (MIT); the code is our own. Known are the games already stored, see below.
// Real gives the true path of a folder behind links, as the local games have it: the same folder is the same game.
public sealed class EpicGames(Func<EpicPlace?> find, Func<(string Id, string Folder, string? Title)[]>? known = null, Func<string, string>? real = null) : IGameSource
{
    public string Name => LibrarySources.Epic;

    private const long Longest = 64 << 20;
    private static readonly JsonDocumentOptions Loose = new() { AllowTrailingCommas = true };

    // An empty file is being written right now, or the launcher has left it behind. Only its age tells.
    private static readonly TimeSpan LeftBehind = TimeSpan.FromMinutes(10);

    // All stored games, also those that are missing: one that comes back in other letters is the same game. A missing one has no folder,
    // because it does not come back only for being known.
    public static (string Id, string Folder, string? Title)[] Known(LibrarySnapshot library) => [.. library.Installations.Where(i => i.Source == LibrarySources.Epic)
        .OrderBy(i => i.State == InstallState.Missing).Select(i => (i.SourceKey, i.State == InstallState.Missing ? "" : i.Folder, (string?)i.Title))];

    // Where the two newer launchers keep the names of the games.
    internal static string NewNames(EpicPlace epic) => Path.Combine(epic.Own, "cache", "prod", "catalog-cache.json");
    internal static string OldNames(EpicPlace epic) => Path.Combine(epic.Shared, "EpicGamesLauncher", "Data", "Catalog", "catcache.bin");

    // Certain: the launcher itself still has its own list of the files in the folder. Deleted: the new launcher says so. Nameless: the list
    // with its name cannot be read right now, so nobody can say whether it is a game or an extra, or what it is called. Early: that list
    // does not name it, and it was installed a moment ago. Listless: there is no such list, or nobody has written it for a while.
    private sealed record Entry(string App, string? Title, string? Folder, bool Complete, bool Certain, string? Space, string? Item, bool Newest = false, bool Deleted = false, bool Nameless = false,
        bool Early = false, bool Listless = false);

    // What the launcher knows about the games of the store. The two newer kinds of files name no title.
    private sealed record Product(string? Title, string? Space, string[] Apps, bool NoGame);

    public SourceResult Read(CancellationToken stop)
    {
        var games = new Dictionary<string, FoundGame>(StringComparer.OrdinalIgnoreCase);
        List<string> problems = [];
        bool any = false, unfinished = false;
        // The letters of an id can differ between the kinds of files. What is stored stays as it is.
        var stored = (known?.Invoke() ?? []).DistinctBy(game => game.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(game => game.Id, StringComparer.OrdinalIgnoreCase);
        if (find() is { } epic)
        {
            List<Entry> entries = [];
            foreach (var read in new[] { Newest, Middle, Oldest })
            {
                if (stop.IsCancellationRequested) return Result(false);
                // One kind that cannot be read says nothing about the other two.
                try { any |= read(epic, entries, problems, stop); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problems.Add($"Epic's list of games could not be read: {error.Message}"); }
                // What was read so far still counts.
                catch (OperationCanceledException) { break; }
            }
            // The new launcher took it away. An older file beside it does not bring it back, but a game that was installed again does.
            var gone = entries.Where(entry => entry.Deleted).Select(entry => entry.App).ToHashSet(StringComparer.OrdinalIgnoreCase);
            gone.ExceptWith(entries.Where(entry => entry.Folder != null && (entry.Newest || Kept(entry.Folder))).Select(entry => entry.App));
            // The same game in several files or several folders: the one that can start counts, then one with a name, then the newer kind of file.
            foreach (var same in entries.Where(entry => !gone.Contains(entry.App)).GroupBy(entry => entry.App, StringComparer.OrdinalIgnoreCase))
            {
                var best = same.Select((entry, order) => (Game: Game(entry, epic), Entry: entry, order)).Where(one => one.Game != null)
                    .OrderBy(one => one.Game!.State).ThenBy(one => one.Entry.Nameless).ThenByDescending(one => one.Entry.Certain).ThenBy(one => one.order).FirstOrDefault();
                if (best.Game is not { } game) continue;
                // One kind of file has its name already.
                if (best.Entry.Title == null && same.FirstOrDefault(entry => entry.Title != null) is { } named)
                    best = best with { Game = game = game with { Title = SteamGames.Clean(named.Title) ?? game.Title }, Entry = best.Entry with { Title = named.Title, Early = false, Nameless = false } };
                if (best.Entry.Nameless && !stored.ContainsKey(same.Key)) continue;
                // Its name comes in a moment, and then also whether it is a game at all. Whoever never had names here does not wait for them.
                if (best.Entry.Early && !stored.ContainsKey(same.Key) && !(best.Entry.Listless && stored.Count == 0))
                {
                    unfinished = true;
                    continue;
                }
                // Of a nameless one that is known only the state is news. Its folder and its name follow with the next look.
                if (best.Entry.Nameless) game = game with { Title = "" };
                // The name of its folder is no better than the one it has.
                else if (best.Entry.Title == null && game.Title != "" && stored.GetValueOrDefault(same.Key).Title is { Length: > 0 } title) game = game with { Title = title };
                games[same.Key] = game with { SourceKey = stored.TryGetValue(same.Key, out var old) ? old.Id : game.SourceKey };
            }
        }
        // A game whose drive is away is not gone, whatever the lists say. One whose folder is not there is, also when a list cannot be read.
        foreach (var (id, folder, _) in stored.Values)
            if (!games.ContainsKey(id) && Drive(folder) is { } drive && (!Directory.Exists(drive) || !Directory.Exists(folder)))
                games[id] = new(LibrarySources.Epic, id, "", "", Directory.Exists(drive) ? InstallState.Missing : InstallState.Offline);
        // Without any file of Epic there is nothing to report, and nothing is known about its games either.
        return Result(any && problems.Count == 0 && !stop.IsCancellationRequested);

        SourceResult Result(bool complete) => new(LibrarySources.Epic, complete, [.. games.Values], problems.Count == 0 ? null : string.Join(" ", problems), Facts: true, Unfinished: unfinished);
    }

    // The old launcher keeps its list of the files of a game in the folder, and takes it away with the game. Saves stay behind.
    private static bool Kept(string folder)
    {
        if (folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(folder)) return false;
        try { return Directory.EnumerateFiles(Path.Combine(folder, ".egstore"), "*.manifest").Any(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string? Drive(string folder) => Path.GetPathRoot(folder) is { Length: > 0 } drive ? drive : null;

    private FoundGame? Game(Entry entry, EpicPlace epic)
    {
        if (entry.Folder is not { Length: > 0 } folder || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(folder)) return null;
        try { folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
        catch (PathTooLongException) { return null; } // Nothing can lie there, and the other games do not suffer from it.
        if (Drive(folder) is not { } drive || drive.Length >= folder.Length) return null; // A whole drive is no game.
        // The lists keep games that are long gone. A folder that is not there is one of them.
        if (!Directory.Exists(folder)) return Directory.Exists(drive) ? null : new(LibrarySources.Epic, entry.App, "", "", InstallState.Offline);
        folder = real?.Invoke(folder) ?? folder;
        var launch = epic.Program == null || Address(entry) is not { } address ? null : new FoundLaunch(epic.Program, [address], ViaLauncher: true);
        return new(LibrarySources.Epic, entry.App, SteamGames.Clean(entry.Title) ?? Path.GetFileName(folder), folder, entry.Complete ? InstallState.Ready : InstallState.Partial, launch, "PC");
    }

    // The new launcher knows only the long form. The values come from files, so nothing but plain names gets into the address.
    private static string? Address(Entry entry) =>
        !Plain(entry.App) ? null : Plain(entry.Space) && Plain(entry.Item) ? $"com.epicgames.launcher://apps/{entry.Space}%3A{entry.Item}%3A{entry.App}?action=launch&silent=true"
            : $"com.epicgames.launcher://apps/{entry.App}?action=launch&silent=true";

    private static bool Plain(string? id) => id is { Length: > 0 and < 200 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    // Since October 2026: one line per change. The last one of an installation counts, and the first line describes the file.
    private static bool Newest(EpicPlace epic, List<Entry> entries, List<string> problems, CancellationToken stop)
    {
        var file = Path.Combine(epic.Own, "installations.jsonl");
        if (!File.Exists(file)) return false;
        var installations = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        int line = 0;
        var lines = Encoded(file);
        // Its first line is always there.
        if (Empty(lines) && !Old(file)) throw new IOException("it is empty right now.");
        foreach (var text in lines.Split('\n'))
        {
            stop.ThrowIfCancellationRequested();
            if (line++ == 0 || string.IsNullOrWhiteSpace(text)) continue;
            // The launcher can be writing the last line right now. Any other line that is broken is a change nobody knows.
            if (Parse(text) is not { } change)
            {
                problems.Add("Epic's list of installations could not be read completely.");
                continue;
            }
            if (Text(change, "installationId") is { } id) installations[id] = change;
        }
        var names = NewNames(epic);
        var (listless, early) = (Old(names), !Old(file));
        var products = Products(names, root =>
            Object(root, "items")?.EnumerateObject().Select(item => Object(item.Value, "item")).OfType<JsonElement>() ?? [], bytes => bytes, problems);
        foreach (var (id, change) in installations)
        {
            if (Text(change, "parentInstallationId") != null || Text(change, "artifactId") is not { } app ||
                Text(change, "platform") is { } platform && !platform.StartsWith("Win", StringComparison.OrdinalIgnoreCase)) continue;
            if (Truth(change, "deleted") == true)
            {
                entries.Add(new(app, null, null, false, false, null, null, Newest: true, Deleted: true));
                continue;
            }
            var item = Text(change, "itemId");
            var product = item == null ? null : products?.GetValueOrDefault(item);
            if (product?.NoGame == true) continue;
            var folder = Text(change, "dir");
            // Not complete, but with a version: a game that is only being updated.
            entries.Add(new(app, product?.Title, folder, Truth(change, "complete") != false || Text(change, "version") != null,
                folder != null && Exists(Path.Combine(folder, ".egstore", id + ".manifest")), Text(change, "namespace") ?? product?.Space, item, Newest: true, Nameless: products == null,
                Early: product == null && early, Listless: listless));
        }
        return true;
    }

    // One file per game, without a title. That stands in a list of the whole store.
    private static bool Middle(EpicPlace epic, List<Entry> entries, List<string> problems, CancellationToken stop)
    {
        var place = Path.Combine(epic.Shared, "EpicOnlineServicesShared", "InstallHelper", "InstalledItems");
        if (!Directory.Exists(place)) return false;
        Dictionary<string, Product>? products = null;
        bool asked = false;
        foreach (var file in Files(place, "*.egi"))
        {
            stop.ThrowIfCancellationRequested();
            if (Load(file, problems) is not { } root || Object(root, "v4") is not { } game || Text(game, "artifactId") is not { } app) continue;
            if (!string.Equals(Text(game, "state"), "Installed", StringComparison.OrdinalIgnoreCase)) continue;
            if (!asked) products = Products(OldNames(epic),
                all => all.ValueKind == JsonValueKind.Array ? all.EnumerateArray() : [], bytes => Convert.FromBase64String(Encoding.ASCII.GetString(bytes)), problems);
            asked = true;
            var (item, product) = products?.FirstOrDefault(one => one.Value.Apps.Contains(app, StringComparer.Ordinal)) ?? default;
            if (product?.NoGame != true) entries.Add(new(app, product?.Title, Text(game, "dir"), true, true, product?.Space, item, Nameless: products == null,
                Early: product == null && !Old(file), Listless: Old(OldNames(epic))));
        }
        return true;
    }

    private static bool Oldest(EpicPlace epic, List<Entry> entries, List<string> problems, CancellationToken stop)
    {
        var place = Path.Combine(epic.Shared, "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(place)) return false;
        Dictionary<string, string>? corrected = null;
        foreach (var file in Files(place, "*.item"))
        {
            stop.ThrowIfCancellationRequested();
            if (Load(file, problems) is not { } game || Text(game, "AppName") is not { } app) continue;
            if (NoGame([.. Texts(game, "AppCategories")], Texts(game, "CompatibleApps"))) continue;
            var folder = Text(game, "InstallLocation");
            bool certain = folder != null && Directory.Exists(folder);
            // After a game was moved by hand this file can name the old place, and a second list the new one.
            if (!certain && (corrected ??= Corrected(epic)).GetValueOrDefault(app) is { } other) folder = other;
            entries.Add(new(app, Text(game, "DisplayName"), folder, Truth(game, "bIsIncompleteInstall") != true, certain, Text(game, "CatalogNamespace"), Text(game, "CatalogItemId")));
        }
        return true;
    }

    private static Dictionary<string, string> Corrected(EpicPlace epic)
    {
        var places = new Dictionary<string, string>(StringComparer.Ordinal);
        var file = Path.Combine(epic.Shared, "UnrealEngineLauncher", "LauncherInstalled.dat");
        if (!File.Exists(file) || Load(file, []) is not { } root || !root.TryGetProperty("InstallationList", out var list) || list.ValueKind != JsonValueKind.Array) return places;
        foreach (var game in list.EnumerateArray())
            if (Text(game, "AppName") is { } app && Text(game, "InstallLocation") is { } folder) places[app] = folder;
        return places;
    }

    // Extras and parts of the Unreal Engine are listed like games. An extra that can be started alone is one.
    private static bool NoGame(string[] categories, IEnumerable<string> apps) =>
        categories.Contains("addons") && !categories.Contains("addons/launchable") || categories.Contains("plugins") || categories.Contains("plugins/engine") ||
        apps.Any(app => app.StartsWith("UE_", StringComparison.Ordinal));

    // By the id of the product. Without this list the games are still there, under the names of their folders. Null: it is there and cannot be
    // read, because the launcher is just writing it. Then its games are not taken for something else.
    private static Dictionary<string, Product>? Products(string file, Func<JsonElement, IEnumerable<JsonElement>> items, Func<byte[], byte[]> text, List<string> problems)
    {
        var products = new Dictionary<string, Product>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > Longest) return products;
            using var all = JsonDocument.Parse(text(Shared(file)), Loose);
            foreach (var item in items(all.RootElement))
            {
                if (Text(item, "id") is not { } id) continue;
                JsonElement[] releases = [.. List(item, "releaseInfo")];
                string[] categories = [.. List(item, "categories").Select(category => Text(category, "path")).OfType<string>()];
                products[id] = new(Text(item, "title"), Text(item, "namespace"), [.. releases.Select(release => Text(release, "appId")).OfType<string>()],
                    NoGame(categories, releases.SelectMany(release => Texts(release, "compatibleApps"))));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
        {
            // One that has been broken for long stays so. The names of the folders have to do then.
            try { if (Old(file)) return []; }
            catch (Exception other) when (other is IOException or UnauthorizedAccessException) { }
            problems.Add("Epic's list of names could not be read.");
            return null;
        }
        return products;
    }

    private static string[] Files(string folder, string pattern) => [.. Directory.GetFiles(folder, pattern).Order(StringComparer.OrdinalIgnoreCase)];

    private static bool Exists(string file) => file.IndexOfAny(Path.GetInvalidPathChars()) < 0 && File.Exists(file);

    private static bool Empty(string text) => string.IsNullOrWhiteSpace(text.Trim('\0'));
    private static bool Old(string file) => DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > LeftBehind;

    // The launcher sometimes leaves an empty file behind. It stands for no game.
    private static JsonElement? Load(string file, List<string> problems)
    {
        try
        {
            var text = Encoded(file);
            bool empty = Empty(text);
            if (empty && Old(file)) return null;
            if (!empty && Parse(text) is { } root) return root;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        problems.Add($"{Path.GetFileName(file)} could not be read.");
        return null;
    }

    // Other programs may go on writing.
    private static byte[] Shared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var all = new MemoryStream();
        stream.CopyTo(all);
        return all.ToArray();
    }

    // The same as a text. Marks in front of it are left away.
    private static string Encoded(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        if (reader.BaseStream.Length > Longest) throw new IOException($"{Path.GetFileName(file)} is too large.");
        return reader.ReadToEnd();
    }

    private static JsonElement? Parse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text, Loose);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    private static JsonElement? Object(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static IEnumerable<JsonElement> List(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    private static IEnumerable<string> Texts(JsonElement from, string name) => List(from, name).Select(Text).OfType<string>();

    private static string? Text(JsonElement from, string name) => from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) ? Text(value) : null;

    // A broken text, for example half a surrogate pair, shows only when it is read.
    private static string? Text(JsonElement value)
    {
        try { return value.ValueKind == JsonValueKind.String && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) ? text : null; }
        catch (InvalidOperationException) { return null; }
    }

    private static bool? Truth(JsonElement from, string name) => from.TryGetProperty(name, out var value) ? value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
}
