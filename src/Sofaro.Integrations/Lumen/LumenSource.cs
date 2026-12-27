using System.Globalization;
using System.Text;
using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Emulation;

namespace Sofaro.Integrations.Lumen;

// Without data, Problem says in plain words why.
public sealed record PriorResult(PriorData? Data, string? Problem);

// Reads the player's Playnite library and what Lumen added to it. Runs on a worker. Playnite must be closed; how to find
// that out belongs to the platform.
// Files with accounts or keys (Konten.json, accounts.json) are not in any list here and are never opened.
public sealed class LumenSource(PlayniteFolder folder, Func<bool> playniteClosed)
{
    private const string Open = "Close Playnite first. Its library can only be read while it is closed.";
    private const string SteamLibrary = "cb91dfc9-b977-43bf-8e70-55f46e410fab", ListMark = "Liste · ";
    private const long MostSeconds = 100L * 366 * 24 * 3600;

    // Lumen fills these lists itself and takes out every game that does not fit its rule. They were never the player's.
    private static readonly HashSet<string> OwnLists = ["Neu", "Kurz", "Angefangen", "Update", "Lange nicht gespielt"];

    // Entries Lumen hides as no games when they were hardly played (LibraryAudit).
    private static readonly HashSet<string> Junk = new(StringComparer.OrdinalIgnoreCase)
        { "gamelaunchhelper", "witness_d3d11", "SPEED2", "60SecondsReatomized", "LH B8880841~AG", "New Game" };

    public PriorResult Read(CancellationToken stop)
    {
        if (!playniteClosed()) return new(null, Open);
        try
        {
            var (games, tags, platforms, genres) = Library();
            // It may have started in between and written into what was just copied.
            if (!playniteClosed()) return new(null, Open);
            stop.ThrowIfCancellationRequested();
            return new(Take(games, tags, platforms, genres), null);
        }
        catch (OperationCanceledException) { return new(null, "Stopped. Nothing was taken over."); }
        catch (InvalidDataException) { return new(null, "Playnite's library cannot be read. Start Playnite once, close it and try again."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(null, $"Playnite's library cannot be read: {error.Message}");
        }
    }

    // The copy lies in memory: the files are read once from start to end, and everything else happens on that copy.
    // So nothing of the player's library is left behind on the disk.
    private (List<Dictionary<string, object?>> Games, List<Dictionary<string, object?>> Tags, List<Dictionary<string, object?>> Platforms, List<Dictionary<string, object?>> Genres) Library()
    {
        string games = Path.Combine(folder.Library, "games.db"), tags = Path.Combine(folder.Library, "tags.db"), platforms = Path.Combine(folder.Library, "platforms.db"),
            genres = Path.Combine(folder.Library, "genres.db");
        var before = (State(games), State(tags), State(platforms), State(genres));
        var copy = (Games: OtherFile.Read(games), Tags: File.Exists(tags) ? OtherFile.Read(tags) : null, Platforms: File.Exists(platforms) ? OtherFile.Read(platforms) : null,
            Genres: File.Exists(genres) ? OtherFile.Read(genres) : null);
        if ((State(games), State(tags), State(platforms), State(genres)) != before) throw new IOException("it changed while it was copied.");
        return (LiteDbFile.Read(copy.Games, "Game"), copy.Tags == null ? [] : LiteDbFile.Read(copy.Tags, "Tag"),
            copy.Platforms == null ? [] : LiteDbFile.Read(copy.Platforms, "Platform"), copy.Genres == null ? [] : LiteDbFile.Read(copy.Genres, "Genre"));

        static (long, DateTime) State(string path) =>
            new FileInfo(path) is { Exists: true } file ? (file.Length, file.LastWriteTimeUtc) : default;
    }

    private PriorData Take(List<Dictionary<string, object?>> games, List<Dictionary<string, object?>> tags, List<Dictionary<string, object?>> platforms, List<Dictionary<string, object?>> genres)
    {
        List<string> notes = [];
        Dictionary<Guid, string> names = Names(tags), consoles = Names(platforms), kinds = Names(genres);
        var emulation = EmulationData.Load();
        var hiding = Hiding(notes);
        var titles = Titles(notes);
        int hiddenByLumen = 0, unsure = 0, broken = 0, impossible = 0, unknown = 0;
        HashSet<string> left = [];

        List<PriorGame> found = [];
        Dictionary<string, string> covers = new(StringComparer.Ordinal), backgrounds = new(StringComparer.Ordinal);
        Dictionary<string, GameText> texts = new(StringComparer.Ordinal);
        foreach (var game in games)
        {
            if (game.GetValueOrDefault("_id") is not Guid id || Text(game, "Name") is not { } title)
            {
                broken++;
                continue;
            }
            long seconds = game.GetValueOrDefault("Playtime") as long? ?? 0;
            // Longer than a life is a damaged value, not a play time.
            if (seconds is < 0 or > MostSeconds)
            {
                impossible++;
                seconds = 0;
            }

            bool hidden = game.GetValueOrDefault("Hidden") is true;
            if (hidden && hiding == null)
            {
                unsure++;
                hidden = false;
            }
            else if (hidden && !hiding!.Value.Player.Contains(id) &&
                (hiding.Value.Lumen.Contains(id) || (folder.HasLumen && seconds < 600 && Junk.Contains(title))))
            {
                hiddenByLumen++;
                hidden = false;
            }

            List<string> lists = [];
            if (game.GetValueOrDefault("Favorite") is true) lists.Add("Favourites");
            foreach (var tag in game.GetValueOrDefault("TagIds") as object?[] ?? [])
            {
                if (tag is not Guid key) continue;
                if (!names.TryGetValue(key, out var name)) unknown++;
                if (name == null || !name.StartsWith(ListMark, StringComparison.Ordinal)) continue;
                name = name[ListMark.Length..].Trim();
                if (OwnLists.Contains(name)) left.Add(name);
                else if (name.Length > 0 && !lists.Contains(name)) lists.Add(name);
            }

            if (Text(game, "CoverImage") is { } cover) covers[id.ToString()] = cover;
            if (Text(game, "BackgroundImage") is { } large) backgrounds[id.ToString()] = large;
            var (steam, own, files) = Start(game);
            string[] on = [.. (game.GetValueOrDefault("PlatformIds") as object?[] ?? []).OfType<Guid>().Select(key => consoles.GetValueOrDefault(key)).OfType<string>()];
            var kind = KindOf(emulation, Text(game, "GameId"), on, game.GetValueOrDefault("Roms") is object?[] { Length: > 0 }, files.FirstOrDefault(),
                game.GetValueOrDefault("PluginId") is Guid plugin && plugin.ToString() == SteamLibrary);
            if (TextOf(game, kinds, emulation, kind) is { } text) texts[id.ToString()] = text;
            found.Add(new(id.ToString(), title, steam, own, files, seconds, game.GetValueOrDefault("LastActivity") as DateTimeOffset?,
                hidden, titles.TryGetValue(id, out var given) && given != title, [.. lists])
            {
                Kind = kind
            });
        }
        if (hiddenByLumen > 0) notes.Add(hiddenByLumen == 1 ? "1 game was hidden by Lumen itself, not by you. It is not hidden in Sofaro." : $"{hiddenByLumen} games were hidden by Lumen itself, not by you. They are not hidden in Sofaro.");
        if (unsure > 0) notes.Add($"{(unsure == 1 ? "1 hidden game stays" : $"{unsure} hidden games stay")} visible, because Lumen's notes about hidden games could not be read.");
        if (left.Count > 0) notes.Add($"Lumen filled these lists by itself, so they were left out: {string.Join(", ", left.Order(StringComparer.Ordinal))}.");
        if (unknown > 0) notes.Add("Some tags of your games have no name in Playnite's files, so entries of your lists may be missing.");
        if (impossible > 0) notes.Add($"{impossible} play time{(impossible == 1 ? "" : "s")} could not be right and {(impossible == 1 ? "was" : "were")} left out.");
        if (broken > 0) notes.Add($"{(broken == 1 ? "1 entry" : $"{broken} entries")} without a title {(broken == 1 ? "was" : "were")} left out.");
        return new([.. found], Settings(notes), [.. notes]) { Covers = covers, Backgrounds = backgrounds, Texts = texts };
    }

    // On old consoles about every fifth entry of Playnite describes a remake. Its date gives it away.
    private static GameText? TextOf(Dictionary<string, object?> game, Dictionary<Guid, string> kinds, EmulationData emulation, string? console)
    {
        var (description, credit) = PlayniteText.Plain(Text(game, "Description"));
        var released = PlayniteText.Released(Text(game, "ReleaseDate"));
        var genre = string.Join(", ", (game.GetValueOrDefault("GenreIds") as object?[] ?? []).OfType<Guid>().Select(key => kinds.GetValueOrDefault(key)?.Trim())
            .Where(name => !string.IsNullOrEmpty(name)).Distinct().Take(3));
        if (description == null && released == null && genre.Length == 0) return null;
        var last = emulation.Systems.FirstOrDefault(system => system.Name == console)?.LastYear;
        return new(PlayniteText.Language(description), description, credit, genre.Length == 0 ? null : genre, released,
            released != null && int.Parse(released[..4], CultureInfo.InvariantCulture) > last);
    }

    private static Dictionary<Guid, string> Names(List<Dictionary<string, object?>> rows)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var row in rows)
            if (row.GetValueOrDefault("_id") is Guid id && row.GetValueOrDefault("Name") is string name) names[id] = name;
        return names;
    }

    // Only for the question "is this the same game?". Lumen marks a port by its platform or by the launcher in its id.
    internal static string? KindOf(EmulationData emulation, string? gameId, string[] platforms, bool emulated, string? file, bool steam)
    {
        if (platforms.Contains(PriorGame.Recompilation) || Launchers.Any(mark => gameId?.StartsWith(mark, StringComparison.Ordinal) == true)) return PriorGame.Recompilation;
        if (!emulated) return steam || platforms.Contains("PC (Windows)") ? PriorGame.Pc : null;
        // The folder knows better than Playnite, which calls some Wii games GameCube. The nearest one counts.
        foreach (var folder in (file ?? "").Split('\\', '/').SkipLast(1).Reverse())
            if (emulation.System(folder) is { } console) return console.Name;
        return platforms.Select(emulation.System).FirstOrDefault(console => console != null)?.Name;
    }

    private static readonly string[] Launchers = ["quiver:", "rl:", "longshot:"];

    // What proves which game this is. An emulated game shares its folder with others, so only its own file counts.
    private static (string? Steam, string? Folder, string[] Files) Start(Dictionary<string, object?> game)
    {
        var folder = Text(game, "InstallDirectory");
        if (folder != null && !Rooted(folder)) folder = null;
        List<string> files = [];
        var roms = game.GetValueOrDefault("Roms") as object?[] ?? [];
        foreach (var rom in roms)
            if (rom is Dictionary<string, object?> entry && Full(Text(entry, "Path")) is { } path) files.Add(path);

        var steam = game.GetValueOrDefault("PluginId") is Guid plugin && plugin.ToString() == SteamLibrary ? AppId(Text(game, "GameId")) : null;
        bool emulated = roms.Length > 0;
        foreach (var item in game.GetValueOrDefault("GameActions") as object?[] ?? [])
        {
            if (item is not Dictionary<string, object?> action || action.GetValueOrDefault("IsPlayAction") is not true) continue;
            var type = Text(action, "Type");
            var path = Text(action, "Path");
            if (type == "Emulator") emulated = true;
            else if (type == "URL" && path != null && SteamLink.Is(path))
                steam ??= SteamLink.AppId(path) is { } number ? AppId(number) : null;
            // A path or a name in the arguments means that the program is only the player for that game.
            else if (type == "File" && !emulated)
            {
                if (Text(action, "Arguments") is { } arguments && (arguments.Contains(@":\") || arguments.Contains(":/") ||
                    arguments.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(a => PriorGame.NamesAGame(a.Trim('"'))))) emulated = true;
                // Outside the game's folder it is a launcher that several games can share. Lumen enters ports that way.
                else if (Full(path) is { } program && (folder == null || Inside(program, folder))) files.Add(program);
            }
        }
        return (steam, emulated ? null : folder, [.. files]);

        string? Full(string? path)
        {
            path = path?.Replace("{InstallDir}", folder?.TrimEnd('\\', '/') ?? "{InstallDir}", StringComparison.OrdinalIgnoreCase);
            if (path == null || path.StartsWith('{')) return null;
            return Rooted(path) ? path : folder == null || path.Contains(':') ? null : folder.TrimEnd('\\', '/') + '\\' + path.TrimStart('\\', '/');
        }
    }

    private static bool Inside(string path, string folder) =>
        path.Replace('/', '\\').StartsWith(folder.Replace('/', '\\').TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    private static bool Rooted(string path) => (path.Length > 2 && path[1] == ':' && path[2] is '\\' or '/') || path.StartsWith(@"\\", StringComparison.Ordinal);

    private static string? AppId(string? text) => uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id != 0
        ? id.ToString(CultureInfo.InvariantCulture) : null;

    private static string? Text(Dictionary<string, object?> values, string name) =>
        values.GetValueOrDefault(name) is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    // Lumen's own files

    // Null when nobody can say who hid a game.
    private (HashSet<Guid> Lumen, HashSet<Guid> Player)? Hiding(List<string> notes)
    {
        HashSet<Guid> lumen = [], player = [];
        // Other versions of a game that Lumen shows as one entry, and the player's answers to its questions.
        bool known = Json("duplikate.json", notes, root =>
        {
            foreach (var main in Members(root, "Merged"))
                foreach (var id in main.Value.EnumerateArray())
                    if (id.GetString() is { } text && text != main.Name) lumen.Add(Guid.Parse(text));
            foreach (var answer in Members(root, "Decided"))
                if (answer.Value.GetString() is { } text && text.StartsWith("hidden ", StringComparison.Ordinal)) player.Add(Guid.Parse(text[7..]));
        });
        // System files of arcade machines, which are no games.
        known &= Json("arcade-bios-hidden.json", notes, root =>
        {
            foreach (var id in root.EnumerateArray()) lumen.Add(Guid.Parse(id.GetString() ?? ""));
        });
        return known ? (lumen, player) : null;
    }

    // The titles Lumen gave to the games it found itself. The newest line counts. Another title now means that the player changed it.
    private Dictionary<Guid, string> Titles(List<string> notes)
    {
        const string name = "localgames-importiert.txt";
        var titles = new Dictionary<Guid, string>();
        try
        {
            var path = Path.Combine(folder.Lumen, name);
            if (!File.Exists(path)) return titles;
            foreach (var line in Encoding.UTF8.GetString(OtherFile.Read(path)).Split('\n'))
                if (line.IndexOf('|') is > 0 and var at && Guid.TryParse(line[..at], out var id)) titles[id] = line[(at + 1)..].Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notes.Add($"Lumen's file {name} could not be read."); }
        return titles;
    }

    private PriorSettings Settings(List<string> notes)
    {
        var settings = new PriorSettings();
        Json("hub-einstellungen.json", notes, root =>
        {
            settings = new(Number("TextSize") ?? settings.TextSize, Switch("ReducedMotion"), Number("RepeatDelayMs") ?? settings.RepeatDelayMs,
                Value("PadGlyphs", JsonValueKind.String)?.GetString() ?? settings.PadGlyphs, Switch("SwapAB"));

            // Playnite holds the favourites of the profile in use. Lumen keeps the others here.
            if (Value("Profiles", JsonValueKind.Array) is { } profiles && Value("ActiveProfile", JsonValueKind.String)?.GetString() is { } active &&
                profiles.EnumerateArray().Any(p => p.TryGetProperty("Name", out var name) && name.GetString() != active &&
                    p.TryGetProperty("Favorites", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0))
                notes.Add($"The favourites come from Lumen's profile \"{active}\", which is in use. Those of the other profiles were left out.");

            JsonElement? Value(string name, JsonValueKind kind) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == kind ? value : null;
            int? Number(string name) => Value(name, JsonValueKind.Number) is { } value && value.TryGetInt32(out int number) ? number : null;
            bool Switch(string name) => Value(name, JsonValueKind.True) != null;
        });
        return settings;
    }

    private static IEnumerable<JsonProperty> Members(JsonElement root, string name) =>
        root.TryGetProperty(name, out var part) && part.ValueKind == JsonValueKind.Object ? part.EnumerateObject() : [];

    // False when the file is there and cannot be understood.
    private bool Json(string name, List<string> notes, Action<JsonElement> read)
    {
        var path = Path.Combine(folder.Lumen, name);
        try
        {
            if (!File.Exists(path)) return true;
            using var file = JsonDocument.Parse(OtherFile.Read(path));
            read(file.RootElement);
            return true;
        }
        // The last two come from values of another kind than expected.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            notes.Add($"Lumen's file {name} could not be read.");
            return false;
        }
    }
}
