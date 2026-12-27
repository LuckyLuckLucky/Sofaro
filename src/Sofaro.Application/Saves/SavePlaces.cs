using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Sofaro.Application.Saves;

internal sealed record SettingRule(string Key, string[] Is, bool Unset = false);
internal sealed record PlaceSetting(string File, string Key, string? Section = null, string? Below = null, string? In = null, SettingRule? When = null,
    string? Root = null, bool Skip = false, bool IsFile = false, bool IsList = false, bool Regions = false, bool EmptyIsHome = false, bool Escapes = false);
internal sealed record PlaceRow(string Id, string Folder, PlaceSetting? Setting = null, int Unit = 0, bool Deep = true, bool Always = false,
    string[]? Only = null, string[]? Shared = null, string? Instead = null, string[]? AtHome = null, bool Needed = false,
    PlaceSetting? Otherwise = null, string? Without = null, string[]? Minor = null, string[]? Except = null);
internal sealed record HomeRow(string Folder, string? File = null, string? Variable = null, bool Exists = false, bool Inside = false, string? Data = null);
internal sealed record EmulatorRow(string Name, string[] Programs, PlaceRow[] Places, HomeRow[]? Homes = null);
internal sealed record BesideRow(string[] Endings);
internal sealed record StandaloneRow(string Marker, string[] Saves, string[] Files, string[] Mods, PlaceRow[] User, PlaceRow[] SteamEmulators);
internal sealed record PlaceTable(EmulatorRow[] Emulators, BesideRow Beside, StandaloneRow Standalone);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(PlaceTable))]
internal sealed partial class PlaceJson : JsonSerializerContext;

// Where the saves of a game can be, from save-places.json. It names folders and never reads a save.
public sealed partial class SavePlaces
{
    private readonly PlaceTable table;
    private readonly Func<string, string?> variable;

    // variable comes first and gives null for a name it does not know. Tests give made-up folders.
    public SavePlaces(Func<string, string?>? variable = null)
    {
        this.variable = Variables(variable);
        using var stream = typeof(SavePlaces).Assembly.GetManifestResourceStream("save-places.json")!;
        table = JsonSerializer.Deserialize(stream, PlaceJson.Default.PlaceTable)!;
    }

    internal static Func<string, string?> Variables(Func<string, string?>? first) => name => first?.Invoke(name) ?? Variable(name);

    private static string? Variable(string name) => name switch
    {
        "APPDATA" => Known(Environment.SpecialFolder.ApplicationData),
        "LOCALAPPDATA" => Known(Environment.SpecialFolder.LocalApplicationData),
        "DOCUMENTS" => Known(Environment.SpecialFolder.MyDocuments), // Also right when OneDrive has moved it.
        "HOME" => Known(Environment.SpecialFolder.UserProfile),
        "PROGRAMDATA" => Known(Environment.SpecialFolder.CommonApplicationData),
        "PUBLIC" or "RPCS3_CONFIG_DIR" => Environment.GetEnvironmentVariable(name),
        _ => null
    };

    private static string? Known(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder) is { Length: > 0 } path ? path : null;

    private EmulatorRow? Row(SaveGame game) => Row(game.Program);

    private EmulatorRow? Row(string program) => table.Emulators.FirstOrDefault(row => SaveNames.FitsAny(row.Programs, Path.GetFileNameWithoutExtension(program)));

    // Null for a game without an emulator.
    public string? Emulator(SaveGame game) => Row(game)?.Name;

    // Program names that always mean "the game or its emulator runs", as patterns without the ending.
    // An emulator installed somewhere else can still use the same folder of the user.
    public string[] Programs(SaveGame game) => Row(game)?.Programs ?? (string.IsNullOrWhiteSpace(game.ProcessName) ? [] : [WithoutExe(game.ProcessName)]);

    internal static string WithoutExe(string name)
    {
        name = Path.GetFileName(name);
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    // True when name is a save of the game file: "Game.srm" of "Game.zip", but not "Game 2.srm" or "Game.zip" itself.
    internal bool Named(SaveGame game, string name) => Stem(game) is { Length: > 0 } stem &&
        name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) && SaveNames.FitsAny(table.Beside.Endings, name[stem.Length..]);

    private static string? Stem(SaveGame game)
    {
        if (game.Content == null) return null;
        var name = Path.GetFileName(game.Content.TrimEnd('\\', '/'));
        // A folder such as "Game v1.2 [BLES01234]" has no ending to cut off.
        var end = Path.GetExtension(name);
        return end.Length is > 1 and <= 5 && !end.Contains(' ') && !end.EndsWith(']') && !end.EndsWith(')') ? name[..^end.Length] : name;
    }

    // The names RetroArch gives the folders of its cores. Own is null when the core of the game says nothing about itself.
    internal sealed record CoreFolders(string? Own, HashSet<string> All);

    // Null: not RetroArch, or nobody knows the core. Then only the file name can say whose save it is.
    internal CoreFolders? Cores(SaveGame game, SaveDisk disk)
    {
        if (game.Core == null || Row(game)?.Name != "RetroArch" || Path.GetDirectoryName(game.Program) is not { } home) return null;
        var settings = Path.Combine(home, "retroarch.cfg");
        var folder = Value(settings, null, "libretro_info_path", false, disk) is { Length: > 0 } other ? Full(settings, other, home, disk) : Path.Combine(home, "info");
        string? own = null;
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (disk.Find(folder) is not { Folder: true }) return new(null, all);
        foreach (var file in disk.List(folder).Where(e => !e.Folder && e.Name.EndsWith(".info", StringComparison.OrdinalIgnoreCase)))
        {
            if (Value(Path.Combine(folder, file.Name), null, "corename", false, disk) is not { Length: > 0 } name) continue;
            all.Add(name);
            if (Path.GetFileNameWithoutExtension(file.Name).Equals(game.Core, StringComparison.OrdinalIgnoreCase)) own = name;
        }
        return new(own, all);
    }

    // Ids of the console, for example "BLES01234" or a title id of 16 digits. What the game says about itself counts,
    // otherwise its path. A game of the PlayStation 3 is opened deep inside its folder, and the name with the id is that of the folder.
    internal static string[] ConsoleIds(SaveGame game)
    {
        if (game.ConsoleId != null && In(game.ConsoleId) is [var own] && own.Length == Plain(game.ConsoleId).Length) return [own];
        if (game.Content == null) return [];
        var path = game.Content.Replace('\\', '/');
        if (path.LastIndexOf("/PS3_GAME/", StringComparison.OrdinalIgnoreCase) is > 0 and var inside) path = path[..inside];
        return In(string.Join('/', path.Split('/').TakeLast(3)));

        static string[] In(string text) => [.. ConsoleId().Matches(text).Select(match => Plain(match.Value)).Distinct(StringComparer.OrdinalIgnoreCase)];
        static string Plain(string id) => id.Replace("-", "").Replace("_", "").Replace(" ", "");
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:[A-Z]{4}[-_ ]?[0-9]{5}|[0-9A-Fa-f]{16})(?![A-Za-z0-9])")]
    private static partial Regex ConsoleId();

    // Every place that is possible, also the ones that do not exist: a restore can bring a folder back.
    // Kept are the places in this game's own backups. A folder that is only found by searching is known by them when it is gone.
    public SavePlace[] Of(SaveGame game, SaveDisk disk, IEnumerable<(string Key, string Folder)>? kept = null)
    {
        List<SavePlace> places = [];
        if (Row(game) is { } emulator) Emulated(game, emulator, disk, places);
        else Standalone(game, disk, places, kept ?? []);
        return [.. places];
    }

    // Whether a place that is not in the list of today can still hold a save of this game. In doubt it can: only the choice
    // of another emulator, another program or a portable folder takes a place away, never something that is just not found.
    internal bool StillPossible(SaveGame game, string key, SaveDisk disk)
    {
        if (Row(game) != null) return false; // The emulator alone decides where it saves.
        if (!key.StartsWith("emulator/", StringComparison.Ordinal) && key != Beside) return !key.StartsWith("user/", StringComparison.Ordinal);
        // An emulator that is not found right now leaves only the game file behind. A program of its own is another installation.
        return !(game.OwnProgram && game.Program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && disk.Has(game.Program));
    }

    private const string Beside = "beside";

    private void Emulated(SaveGame game, EmulatorRow emulator, SaveDisk disk, List<SavePlace> places)
    {
        var program = Path.GetDirectoryName(game.Program) ?? game.Folder;
        // Without its drive every file that says where it saves would look as if it had never been there.
        if (disk.Away(game.Program)) throw new UnclearPlaceException($"The drive is not there: {program}", away: true);
        var (home, data) = emulator.Homes == null ? (program, program) : Home(emulator.Homes, program, disk);
        foreach (var row in emulator.Places)
            if (!Add(emulator, row, home, data, disk, places)) break;
        if (game.Content != null && Path.GetDirectoryName(game.Content.TrimEnd('\\', '/')) is { Length: > 0 } beside)
            places.Add(new(Beside, beside, "beside the game", 1, [.. table.Beside.Endings.Select(end => "*" + end)], Deep: false));
    }

    // The folder with the settings of the emulator and the one with its data, by its own rules. Exactly one counts.
    private (string Settings, string Data) Home(HomeRow[] homes, string program, SaveDisk disk)
    {
        foreach (var row in homes)
        {
            var file = row.File == null ? null : Path.Combine(program, row.File);
            if (file != null && !disk.Has(file) || row.Variable != null && string.IsNullOrEmpty(variable(row.Variable)) || Expand(row.Folder, program) is not { } folder) continue;
            if (row.Inside)
            {
                using var reader = new StreamReader(disk.Read(file!, inMotion: true));
                if (reader.ReadLine()?.Trim() is { Length: > 0 } named) folder = Full(file!, named, folder, disk);
            }
            Reachable(folder, disk);
            if (row.Exists && disk.Find(folder) is not { Folder: true }) continue;
            if (row.Data == null) return (folder, folder);
            return (folder, Reachable(Expand(row.Data, program) ?? throw new UnclearPlaceException($"No folder for {row.Data}"), disk));
        }
        throw new UnclearPlaceException($"Nobody knows where {program} keeps its data");
    }

    // JAP is only in the names of the default folders.
    private static readonly string[] Regions = ["USA", "EUR", "JPN"];

    // False: without this place the others say nothing, so there are none.
    private bool Add(EmulatorRow emulator, PlaceRow row, string home, string data, SaveDisk disk, List<SavePlace> places)
    {
        if (row.Without != null && places.Any(p => p.Key == Key(row.Without) && disk.Find(p.Folder) is { Folder: true })) return Unused();
        string Key(string id) => $"emulator/{emulator.Name}/{id}";

        // The emulator no longer looks there. The place stays known, so older backups do not report its files as lost.
        bool Unused()
        {
            if (Expand(row.Folder, data) is { } old) places.Add(new(Key(row.Id), old, "emulator table", Math.Max(1, row.Unit), [], Rest: true));
            return true;
        }

        var (folder, only, shared) = (row.Folder == "" ? null : Expand(row.Folder, data), row.Only, row.Shared);
        foreach (var setting in new[] { row.Setting, row.Otherwise }.OfType<PlaceSetting>())
        {
            var file = Path.GetFullPath(Path.Combine(home, setting.File));
            string? Read(string key) => Value(file, setting.Section, key, setting.Escapes, disk);
            bool counts = setting.When is not { } rule || (Read(rule.Key) is { Length: > 0 } now ? rule.Is.Contains(now, StringComparer.OrdinalIgnoreCase) : rule.Unset);
            if (!counts && setting.Skip) return Unused();
            if (counts && Read(setting.Key) is { } value && (value.Length > 0 || setting.EmptyIsHome))
            {
                if (setting.IsList && value.Contains(';')) throw new UnclearPlaceException($"{file} names several folders for saves");
                var start = places.FirstOrDefault(p => setting.In != null && p.Key == Key(setting.In))?.Folder ?? home;
                if (setting.Root != null && value.StartsWith(setting.Root, StringComparison.Ordinal))
                {
                    if (Read(setting.Root) is { Length: > 0 } other) start = Full(file, other, home, disk);
                    value = value[setting.Root.Length..].TrimStart('\\', '/');
                }
                folder = Full(file, value, start, disk);
                if (setting.IsFile)
                {
                    if (row.Needed && !disk.Has(folder)) throw new UnclearPlaceException($"This file is missing: {folder}");
                    // "#" would mean a digit in a pattern.
                    var name = Path.GetFileName(folder).Replace('#', '?');
                    if (setting.Regions) foreach (var region in Regions.Append("JAP")) name = name.Replace($".{region}.", ".*.", StringComparison.OrdinalIgnoreCase);
                    only = shared = [name];
                    folder = Path.GetDirectoryName(folder);
                }
                else if (setting.Regions && Regions.Contains(Path.GetFileName(folder.TrimEnd('\\', '/')), StringComparer.OrdinalIgnoreCase))
                    folder = Path.GetDirectoryName(folder.TrimEnd('\\', '/'));
                if (setting.Below != null) folder = Path.GetFullPath(Path.Combine(folder!, setting.Below));
                // Nobody backs up a whole drive. But saying "no saves" would be wrong.
                if (folder == null || Path.GetDirectoryName(folder.TrimEnd('\\', '/')) == null) throw new UnclearPlaceException($"{file} names a whole drive for saves");
                if (row.Instead != null)
                    for (int i = 0; i < places.Count; i++)
                        if (places[i].Only?.Contains(row.Instead) == true) places[i] = places[i] with { Only = [.. places[i].Only!.Where(pattern => pattern != row.Instead)] };
                break;
            }
        }
        if (folder == null)
        {
            if (row.Needed) places.Clear();
            return !row.Needed;
        }
        if (row.AtHome != null && Same(folder, data)) (only, shared) = (row.AtHome, shared?.Contains("**") == true ? row.AtHome : shared);
        // A folder counts once. What this row adds to it belongs to the place that is there already.
        if (places.FindIndex(p => Same(p.Folder, folder)) is >= 0 and var at && (!row.Deep || only != null && places[at].Only != null))
        {
            var place = places[at];
            places[at] = place with { Only = place.Only == null ? null : [.. place.Only, .. only ?? ["*"]], Shared = [.. place.Shared ?? [], .. shared ?? []], Except = [.. place.Except ?? [], .. row.Except ?? []] };
        }
        else places.Add(new(Key(row.Id), folder, "emulator table", Math.Max(1, row.Unit), only, shared, row.Deep, Rest: true) { Except = row.Except });
        return true;
    }

    // The names under which a game of its own can have a folder of the user: its program and its folder.
    internal string[] Names(SaveGame game) => Names(game.Program, game.Folder, game.ProcessName);

    private string[] Names(string program, string folder, string? process) => Row(program) != null ? [] : [.. new[] { WithoutExe(SaveNames.Below(folder, program) ? program : process ?? ""), Path.GetFileName(folder.TrimEnd('\\', '/')) }
        .Where(name => name.Length > 0 && SaveNames.Safe(name)).Distinct(StringComparer.OrdinalIgnoreCase)];

    // Whether something lies in a folder of the user under this name. In doubt it does.
    internal bool HoldsAnything(SaveGame game, string name, SaveDisk disk)
    {
        try { return table.Standalone.User.Any(row => Expand(row.Folder.Replace("{name}", name), game.Folder) is { } folder && (disk.Away(folder) || disk.HoldsAnything(folder))); }
        catch (Exception error) when (SaveDisk.Failed(error)) { return true; }
    }

    private static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private void Standalone(SaveGame game, SaveDisk disk, List<SavePlace> places, IEnumerable<(string Key, string Folder)> kept)
    {
        var rules = table.Standalone;
        var home = game.Folder;
        var others = (game.Others ?? []).Where(other => Row(other.Program) == null).ToArray();
        var taken = others.SelectMany(other => Names(other.Program, other.Folder, other.ProcessName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Path.IsPathFullyQualified(home))
        {
            foreach (var name in Own(rules.Saves).Concat(Lost(kept, home, disk)).DistinctBy(name => name.ToLowerInvariant()))
                places.Add(new(InGame + name.ToLowerInvariant(), Path.Combine(home, name), "folder of the game"));
            places.Add(new(GameItself, home, "folder of the game", 0, rules.Files, Deep: false));
            foreach (var name in Own(rules.Mods))
                places.Add(new(InGame + name.ToLowerInvariant(), Path.Combine(home, name), "folder of the game", Part: SaveParts.Mods));
        }
        // A portable game never looks into the folders of the user, so what lies there is old.
        bool portable = Path.IsPathFullyQualified(home) && disk.Has(Path.Combine(home, rules.Marker));
        foreach (var row in rules.User.Where(row => row.Always || !portable))
            foreach (var name in Names(game).Concat(game.OldNames ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
                // Another game can have the old name now. Two versions of one program often go on saving in the same folder, so it is still
                // read, and the save in it is never called safe without being stored. But nothing in it belongs to this game without a proof.
                if (Expand(row.Folder.Replace("{name}", name), home) is { } folder)
                    places.Add(new($"user/{row.Id}/{name.ToLowerInvariant()}", folder, "folder of the user") { Minor = row.Minor, Contested = taken.Contains(name) });
        if (game.AppId is { Length: > 0 } app && app.All(char.IsAsciiDigit))
            foreach (var row in rules.SteamEmulators)
                if (Expand(row.Folder.Replace("{appid}", app), home) is { } folder)
                    places.Add(new($"steam-emulator/{row.Id}", folder, "Steam emulator") { Minor = [.. SteamNotes, $"remote/{app}/achievements.json"] }); // EMPRESS keeps the progress there, beside the saves.

        // Two entries for one folder, or the folder of another game inside of this one.
        for (int i = 0; i < places.Count; i++)
            if (InsideGame(places[i].Key) && others.Any(other => other.Folder.Length > 0 && (Same(other.Folder, home) ||
                SaveNames.Below(home, other.Folder) && (Same(other.Folder, places[i].Folder) || SaveNames.Below(other.Folder, places[i].Folder)))))
                places[i] = places[i] with { Contested = true };

        // Folders that exist under one of the names, and the names themselves when there is none.
        // Some ports keep them deeper, as in "profile/save".
        string[] Own(string[] patterns)
        {
            try
            {
                string[] found = disk.Find(home) is { Folder: true } ? [.. ReferenceEquals(patterns, rules.Mods) ? disk.List(home).Where(e => e.Folder && SaveNames.FitsAny(patterns, e.Name)).Select(e => e.Name) : Inside(patterns, home, disk)] : [];
                return [.. found.Concat(patterns.Where(p => !p.Contains('*'))).Distinct(StringComparer.OrdinalIgnoreCase)];
            }
            catch (Exception error) when (SaveDisk.Failed(error)) { return [.. patterns.Where(p => !p.Contains('*'))]; }
        }
    }

    // The key of a folder inside the folder of the game, with the path below it in small letters.
    private const string InGame = "own/";
    // The folder of the game itself, for saves that lie directly in it.
    private const string GameItself = "own";

    internal static bool InsideGame(string key) => key == GameItself || key.StartsWith(InGame, StringComparison.Ordinal);

    // Folders that are gone but lie in a backup. A backup is only a file, so its word counts for nothing but this:
    // the search would find the folder by itself if it were there.
    private IEnumerable<string> Lost(IEnumerable<(string Key, string Folder)> kept, string home, SaveDisk disk)
    {
        foreach (var (key, folder) in kept)
        {
            if (!key.StartsWith(InGame, StringComparison.Ordinal)) continue;
            var path = key[InGame.Length..];
            // Only the folder says which letters are large ones.
            if (folder.Replace('\\', '/') is var told && told.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase)) path = told[^path.Length..];
            if (Findable(path) && Free(path)) yield return path;
        }

        bool Findable(string path) => SaveNames.Safe(path) && path.Split('/') is var parts && parts.Length <= Deepest + 1 &&
            SaveNames.FitsAny(table.Standalone.Saves, parts[^1]) &&
            !parts[..^1].Any(part => SaveNames.FitsAny(table.Standalone.Saves, part) || SaveNames.FitsAny(table.Standalone.Mods, part));

        // The search follows no link, and a file is no folder.
        bool Free(string path)
        {
            try
            {
                var at = home;
                foreach (var part in path.Split('/'))
                {
                    at = Path.Combine(at, part);
                    if (disk.Find(at) is not { } entry) return true;
                    if (entry is not { Folder: true, Link: false }) return false;
                }
                return true;
            }
            catch (Exception error) when (SaveDisk.Failed(error)) { return false; }
        }
    }

    private static readonly string[] SteamNotes = ["achievements.*", "leaderboards.ini", "leaderboard/**", "stats.ini", "stats/**", "playtime.txt", "images/**"];

    // A folder with thousands of others is no profile, so the search ends early.
    private const int MostFolders = 200, Deepest = 2;

    private IEnumerable<string> Inside(string[] patterns, string home, SaveDisk disk)
    {
        var open = new Queue<(string Path, int Depth)>([("", 0)]);
        for (int seen = 0; seen < MostFolders && open.TryDequeue(out var next); seen++)
        {
            DiskEntry[] entries;
            try { entries = disk.List(Path.Combine(home, next.Path)); }
            catch (Exception error) when (next.Depth > 0 && SaveDisk.Failed(error)) { continue; }
            foreach (var entry in entries.Where(e => e.Folder && !e.Link).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                var path = next.Depth == 0 ? entry.Name : next.Path + "/" + entry.Name;
                // What a mod brings along is not the save of the player.
                if (SaveNames.FitsAny(patterns, entry.Name)) yield return path;
                else if (next.Depth < Deepest && !SaveNames.FitsAny(table.Standalone.Mods, entry.Name)) open.Enqueue((path, next.Depth + 1));
            }
        }
    }

    private string? Expand(string folder, string home)
    {
        if (folder.StartsWith('%'))
        {
            int end = folder.IndexOf('%', 1);
            return variable(folder[1..end]) is { Length: > 0 } root ? Path.GetFullPath(Path.Combine(root, folder[(end + 1)..].TrimStart('/'))) : null;
        }
        return Path.IsPathFullyQualified(home) ? Path.GetFullPath(Path.Combine(home, folder)) : null;
    }

    // Reads the one line that is asked for. Such files can also hold passwords, so nothing else is kept or reported.
    // A file that cannot be read is an error: the default folder could hold old saves, and they would pass for the real ones.
    // Null: not there. Empty: there without a value. Escapes: a backslash is written twice, as in TOML and in the files of Qt.
    private static string? Value(string file, string? section, string key, bool escapes, SaveDisk disk)
    {
        if (!disk.Has(file)) return null;
        using var reader = new StreamReader(disk.Read(file, inMotion: true));
        var form = Path.GetExtension(file).ToLowerInvariant();
        if (form is ".json" or ".xml")
        {
            try { return (form == ".xml" ? Xml(reader, key) : Json(reader, key))?.Trim(); }
            catch (Exception error) when (error is JsonException or XmlException) { throw new UnclearPlaceException($"{file} cannot be understood"); }
        }
        bool yaml = form == ".yml";
        bool inside = section == null;
        string? value = null;
        while (reader.ReadLine() is { } line)
        {
            var text = line.Trim();
            if (section != null && text.StartsWith('['))
            {
                inside = text.TrimEnd(']').TrimStart('[').Trim().Equals(section, StringComparison.OrdinalIgnoreCase);
                continue;
            }
            // A key of YAML can hold a colon itself, but it ends with one before a space or the end of the line.
            int equal = yaml ? (text + " ").IndexOf(": ", StringComparison.Ordinal) : text.IndexOf('=');
            if (!inside || equal < 0) continue;
            var name = text.AsSpan(0, equal).Trim();
            // Qt keeps a value beside the note that it is not used.
            if (escapes && name.Equals(key + @"\default", StringComparison.OrdinalIgnoreCase) && text.AsSpan(equal + 1).Trim().Equals("true", StringComparison.OrdinalIgnoreCase)) return null;
            if (value == null && name.Equals(key, StringComparison.OrdinalIgnoreCase)) value = text[(equal + 1)..].Trim();
        }
        if (value == null) return null;
        if (yaml)
        {
            if (value.Length > 0 && value[0] is '|' or '>' or '&' or '*' or '{' or '[' or '!') throw new UnclearPlaceException($"{key} in {file} is not clear");
            if (value.Length > 0 && value[0] is not ('"' or '\'') && value.IndexOf(" #", StringComparison.Ordinal) is > 0 and var note) value = value[..note].TrimEnd();
            escapes = value.StartsWith('"');
        }
        if (value.Length > 0 && value[0] is '"' or '\'')
        {
            char quote = value[0];
            int end = 1;
            while (end < value.Length && value[end] != quote) end += escapes && quote == '"' && value[end] == '\\' ? 2 : 1;
            if (end >= value.Length || value.StartsWith("\"\"\"") || value.StartsWith("'''")) throw new UnclearPlaceException($"{key} in {file} is not clear");
            value = value[1..end];
            if (quote == '\'') escapes = false;
        }
        if (escapes) value = Unescape(value) ?? throw new UnclearPlaceException($"{key} in {file} is not clear");
        return section == null && value == "default" ? "" : value; // RetroArch
    }

    private static string? Xml(TextReader reader, string key) =>
        XDocument.Load(XmlReader.Create(reader)).Descendants().FirstOrDefault(e => e.Name.LocalName == key)?.Value;

    // The key alone or inside one of the parts of the file.
    private static string? Json(TextReader reader, string key)
    {
        using var document = JsonDocument.Parse(reader.ReadToEnd());
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        foreach (var part in root.EnumerateObject().Select(p => p.Value).Where(v => v.ValueKind == JsonValueKind.Object).Prepend(root))
            if (part.TryGetProperty(key, out var value))
                return value.ValueKind switch { JsonValueKind.String => value.GetString(), JsonValueKind.Null => null, _ => throw new JsonException() };
        return null;
    }

    private static string? Unescape(string value)
    {
        if (!value.Contains('\\')) return value;
        var text = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\') { text.Append(value[i]); continue; }
            if (++i == value.Length) return null;
            int digits = value[i] switch { 'x' => 4, 'u' => 4, 'U' => 8, _ => 0 };
            if (digits == 0)
            {
                if (value[i] is not ('\\' or '"' or '\'')) return null; // Nothing else belongs into a path.
                text.Append(value[i]);
                continue;
            }
            int end = i + 1;
            while (end < value.Length && end - i <= digits && char.IsAsciiHexDigit(value[end])) end++;
            // Qt writes as few digits as it needs, TOML always all of them.
            if (!int.TryParse(value.AsSpan(i + 1, end - i - 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code) ||
                value[i] != 'x' && end - i - 1 != digits || code > 0x10FFFF || digits == 8 && code is >= 0xD800 and < 0xE000) return null;
            text.Append(code > 0xFFFF ? char.ConvertFromUtf32(code) : ((char)code).ToString());
            i = end - 1;
        }
        return text.ToString();
    }

    // A folder named by a setting. In doubt it is an error and never the default folder.
    private static string Full(string file, string value, string home, SaveDisk disk)
    {
        // RetroArch writes ":" for its own folder.
        if (value.StartsWith(':')) value = value[1..].TrimStart('\\', '/');
        if (value.Any(c => c < ' ' || c is '<' or '>' or '|' or '"' or '*' or '?' or '\uFFFD')) throw new UnclearPlaceException($"{file} names a folder that is no path");
        return Reachable(Path.GetFullPath(Path.Combine(home, value)), disk);
    }

    // Saves on a drive that is not there are not gone.
    private static string Reachable(string folder, SaveDisk disk) =>
        Path.GetPathRoot(folder) is { Length: > 0 } && !disk.Away(folder) ? folder : throw new UnclearPlaceException($"The drive is not there: {folder}", away: true);
}

// Nobody can say where the saves are. The backup fails and is tried again.
internal sealed class UnclearPlaceException(string message, bool away = false) : IOException(message)
{
    internal bool Away => away; // Only a drive is missing.
}
