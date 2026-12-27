using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sofaro.Core;

namespace Sofaro.Integrations.Mods;

internal readonly record struct ModMove(string From, string To);

// A mod with what has to be moved to switch it, and what its files look like right now.
internal sealed record FoundMod(GameMod Mod, ModMove[] Moves, string Stamp);

// What was seen in the folder of a game. A switch is only made for mods that still look like this. Others: folders of other games of the library.
public sealed class ModScan
{
    internal string Folder { get; }
    internal string[] Others { get; }
    internal FoundMod[] Found { get; }
    public GameMod[] Mods => [.. Found.Select(one => one.Mod)];
    internal ModScan(string folder, string[] others, FoundMod[] found) => (Folder, Others, Found) = (folder, others, found);
}

/// <summary>Finds the mods in the folder of a game. After Lumen 1.5 (ModScanner.cs), with the way r2modmanPlus (MIT) marks files that are off: ".old" behind
/// their names. Off means: BepInEx and MelonLoader do not look into the folder "plugins_off" or "Mods_off" beside their own one, and SMAPI passes over a
/// folder whose name begins with a dot. Only reads, and follows no links.</summary>
public static class ModFolder
{
    public const string Off = "_off";
    private const string OfLumen = "_aus";
    private const int MostRoots = 30;
    internal const int MostFiles = 20_000;
    private static readonly string[] Marks = [".old", ".disabled"];
    // They come with SMAPI itself.
    private static readonly string[] OfSmapi = ["ConsoleCommands", "ErrorHandler", "SaveBackup"];
    private static readonly EnumerationOptions Here = new() { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System, IgnoreInaccessible = false };
    private static readonly EnumerationOptions Deep = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false, RecurseSubdirectories = true };

    // Throws IOException or UnauthorizedAccessException when a folder that holds mods cannot be read: half a list would switch the rest off in a set.
    // Most is only another number in a test.
    public static ModScan Scan(string folder, IEnumerable<string>? others = null, CancellationToken stop = default, int most = MostFiles)
    {
        List<FoundMod> found = [];
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string[] strange = [.. (others ?? []).Where(one => one.Length > 0).Select(one => Path.TrimEndingDirectorySeparator(Path.GetFullPath(one))).Where(one => Below(folder, one))];
        if (folder.Length > 3 && IsFolder(folder))
            // Copies often have one folder around the game. In a collection of games the folders are those of the others.
            foreach (var root in new[] { folder }.Concat(Folders(folder).Where(inner => !strange.Any(other => Same(other, inner) || Below(inner, other))).Take(MostRoots)))
            {
                stop.ThrowIfCancellationRequested();
                var place = Path.GetRelativePath(folder, root).Replace('\\', '/');
                var bepInEx = Path.Combine(root, "BepInEx");
                if (IsFolder(bepInEx) && IsFolder(Path.Combine(bepInEx, "core"))) Moved(found, $"bepinex|{place}", ModLoader.BepInEx, [Path.Combine(bepInEx, "plugins"), Path.Combine(bepInEx, "patchers")], most);
                if (IsFolder(Path.Combine(root, "MelonLoader"))) Moved(found, $"melon|{place}", ModLoader.MelonLoader, [Path.Combine(root, "Mods"), Path.Combine(root, "Plugins")], most);
                if (File.Exists(Path.Combine(root, "StardewModdingAPI.exe")) || File.Exists(Path.Combine(root, "StardewModdingAPI.dll"))) Dotted(found, $"smapi|{place}", Path.Combine(root, "Mods"), most);
            }
        return new(folder, strange, [.. found]);
    }

    private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
    internal static bool Below(string root, string path) => path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // A part of a mod in one of the folders of its loader. Home: where it lies when it is on. Files that sleep have a mark behind their names.
    private sealed record Part(string Path, string Home, bool Away, string[] Asleep, bool IsFolder)
    {
        internal bool On => !Away && Asleep.Length == 0;
        // The way to off is one move. The way to on is one move, and then a new name for each file that sleeps.
        internal IEnumerable<ModMove> Moves(bool on, string off)
        {
            if (!on) return [new(Path, System.IO.Path.Combine(off, System.IO.Path.GetFileName(Home)))];
            var wakes = Asleep.Select(file => IsFolder ? System.IO.Path.Combine(Home, System.IO.Path.GetRelativePath(Path, file)) : Home + Mark(file)).Select(file => new ModMove(file, file[..^Mark(file)!.Length]));
            return !IsFolder && Asleep.Length > 0 ? [new(Path, Home)] : [.. Away ? new[] { new ModMove(Path, Home) } : [], .. wakes];
        }
        // Something that is not moved itself lies where one of its files has to go.
        internal bool Blocked(bool on, string off) => on ? Away && System.IO.Path.Exists(Home) || Asleep.Any(file => IsFolder ? System.IO.Path.Exists(file[..^Mark(file)!.Length]) : System.IO.Path.Exists(Home))
            : System.IO.Path.Exists(System.IO.Path.Combine(off, System.IO.Path.GetFileName(Home)));
    }

    private static string? Mark(string file) => Marks.FirstOrDefault(end => file.EndsWith(end, StringComparison.OrdinalIgnoreCase));
    private static bool Sleeps(string file) => Marks.Any(end => file.EndsWith(".dll" + end, StringComparison.OrdinalIgnoreCase));
    private static bool Works(string file) => file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    // Mods that go into a folder beside their own one. What has the same name in several folders of the loader is one mod and goes together.
    private static void Moved(List<FoundMod> found, string key, ModLoader loader, string[] folders, int most)
    {
        Dictionary<string, List<(string Folder, Part Part)>> all = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, (string Path, ModTrouble Why, bool On)> stuck = new(StringComparer.OrdinalIgnoreCase);
        foreach (var own in folders)
            foreach (var (place, away) in new[] { (own, false), (own + Off, true), (own + OfLumen, true) })
            {
                if (!IsFolder(place)) continue;
                foreach (var path in Directory.EnumerateFileSystemEntries(place, "*", Here))
                {
                    var name = Path.GetFileName(path);
                    bool isFolder = Directory.Exists(path);
                    if (!isFolder && !Works(name) && !Sleeps(name)) continue;
                    var plain = !isFolder && Sleeps(name) ? name[..^Mark(name)!.Length] : name;
                    string[] asleep = !isFolder && Sleeps(name) ? [path] : [];
                    if (isFolder)
                    {
                        // One mod that cannot be looked at takes nothing away from the others.
                        if (Trouble(path, most, out var files) is var why && why != ModTrouble.None)
                        {
                            stuck.TryAdd(plain, (path, why, !away));
                            continue;
                        }
                        bool works = files.Any(Works);
                        // Pictures or songs for other mods are no mod.
                        if (!works && !files.Any(Sleeps) && !File.Exists(Path.Combine(path, "manifest.json"))) continue;
                        if (!works && files.Any(Sleeps)) asleep = [.. files.Where(file => Mark(file) != null)];
                    }
                    if (!all.TryGetValue(plain, out var list)) all[plain] = list = [];
                    list.Add((own, new(path, Path.Combine(own, plain), away, asleep, isFolder)));
                }
            }
        foreach (var (name, (path, why, on)) in stuck)
        {
            var (title, version, ids, needs) = About(path, name);
            all.Remove(name);
            found.Add(new(new($"{key}|{name.ToLowerInvariant()}", title, loader, on, version, why) { Ids = ids, Needs = needs }, [], ""));
        }
        foreach (var (name, parts) in all)
        {
            var (title, version, ids, needs) = About(parts[0].Part.Path, name);
            // The part in the first folder says it, a patcher alone for itself.
            bool on = parts.Where(one => one.Folder == parts[0].Folder).Any(one => one.Part.On), twice = parts.GroupBy(one => one.Folder).Any(same => same.Count() > 1);
            (string Folder, Part Part)[] turn = [.. parts.Where(one => one.Part.On == on)];
            var why = twice ? ModTrouble.Twice : turn.Any(one => one.Part.Blocked(!on, one.Folder + Off)) ? ModTrouble.InTheWay : ModTrouble.None;
            ModMove[] moves = why != ModTrouble.None ? [] : [.. turn.SelectMany(one => one.Part.Moves(!on, one.Folder + Off))];
            var stamp = Stamp(turn.Select(one => one.Part.Path), most);
            found.Add(new(new($"{key}|{name.ToLowerInvariant()}", title, loader, on, version, why) { Ids = ids, Needs = needs }, moves, stamp));
        }
    }

    private static void Dotted(List<FoundMod> found, string key, string mods, int most)
    {
        if (!IsFolder(mods)) return;
        foreach (var same in Folders(mods).GroupBy(path => Path.GetFileName(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase))
        {
            if (same.Key.Length == 0 || OfSmapi.Contains(same.Key, StringComparer.OrdinalIgnoreCase)) continue;
            var path = same.First();
            bool on = same.Any(one => Path.GetFileName(one)[0] != '.');
            var why = Trouble(path, most, out var files);
            var manifests = files.Where(file => Path.GetFileName(file).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (manifests.Length == 0 && why == ModTrouble.None) continue;
            var all = manifests.Select(Smapi).ToArray();
            // Several in one folder belong together and have the name of the folder.
            var (title, version) = all is [var only] ? (only.Name ?? same.Key, only.Version) : (same.Key, null);
            string[] ids = [.. all.Select(one => one.Id).OfType<string>()];
            if (same.Count() > 1) why = ModTrouble.Twice;
            var to = Path.Combine(mods, on ? "." + same.Key : same.Key);
            if (why == ModTrouble.None && Path.Exists(to)) why = ModTrouble.InTheWay;
            found.Add(new(new($"{key}|{same.Key.ToLowerInvariant()}", title, ModLoader.Smapi, on, version, why) { Ids = ids, Needs = [.. all.SelectMany(one => one.Needs).Except(ids, StringComparer.OrdinalIgnoreCase)] },
                why == ModTrouble.None ? [new(path, to)] : [], why == ModTrouble.None ? Stamp([path], most) : ""));
        }
    }

    // The file of Thunderstore: {"name":"X","version_number":"1.0.0","dependencies":["Author-Other-1.2.0"]}. Its folder is called "Author-X".
    private static (string Name, string? Version, string[] Ids, string[] Needs) About(string path, string name)
    {
        if (!Directory.Exists(path)) return (Path.GetFileNameWithoutExtension(name), null, [], []);
        if ((Read(Path.Combine(path, "manifest.json")) ?? Read(Path.Combine(path, "manifest.json.old"))) is not { } json) return (name, null, [name], []);
        using (json)
        {
            var root = json.RootElement;
            string[] needs = root.TryGetProperty("dependencies", out var list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray().Where(one => one.ValueKind == JsonValueKind.String).Select(one => one.GetString()!)
                .Select(one => one.LastIndexOf('-') is > 0 and var end ? one[..end] : one)] : [];
            return (Text(root, "name")?.Replace('_', ' ') ?? name, Text(root, "version_number"), [name], needs);
        }
    }

    // {"Name":"X","Version":"1.0","UniqueID":"a.x","Dependencies":[{"UniqueID":"b","IsRequired":true}],"ContentPackFor":{"UniqueID":"c"}}
    private static (string? Name, string? Version, string? Id, string[] Needs) Smapi(string file)
    {
        if (Read(file) is not { } json) return (null, null, null, []);
        using (json)
        {
            var root = json.RootElement;
            List<string> needs = [];
            if (Value(root, "Dependencies") is { ValueKind: JsonValueKind.Array } list)
                needs.AddRange(list.EnumerateArray().Where(one => Value(one, "IsRequired") is not { ValueKind: JsonValueKind.False }).Select(one => Text(one, "UniqueID")).OfType<string>());
            if (Value(root, "ContentPackFor") is { } pack && Text(pack, "UniqueID") is { } id) needs.Add(id);
            return (Text(root, "Name"), Text(root, "Version"), Text(root, "UniqueID"), [.. needs]);
        }
    }

    private static JsonDocument? Read(string file)
    {
        try
        {
            if (new FileInfo(file) is not { Exists: true, Length: > 0 and < 1 << 20 } one || (one.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            var json = JsonDocument.Parse(File.ReadAllText(file), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (json.RootElement.ValueKind == JsonValueKind.Object) return json;
            json.Dispose();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    // SMAPI does not look at capitals.
    private static JsonElement? Value(JsonElement from, string name)
    {
        if (from.ValueKind != JsonValueKind.Object) return null;
        foreach (var one in from.EnumerateObject()) if (one.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return one.Value;
        return null;
    }

    private static string? Text(JsonElement from, string name) => Value(from, name) is { ValueKind: JsonValueKind.String } value && value.GetString()!.ReplaceLineEndings(" ").Trim() is { Length: > 0 and < 200 } text ? text : null;

    // Names, lengths and times of all files that would be moved. A new version or a changed setting gives another one.
    private static string Stamp(IEnumerable<string> places, int most)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var from in places)
        {
            if (Directory.Exists(from) && Trouble(from, most, out _) != ModTrouble.None) return "";
            foreach (var file in (Directory.Exists(from) ? Directory.EnumerateFiles(from, "*", Deep) : [from]).Order(StringComparer.Ordinal))
                hash.AppendData(Encoding.UTF8.GetBytes($"{file}|{new FileInfo(file).Length}|{File.GetLastWriteTimeUtc(file).Ticks}\n"));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static ModTrouble Trouble(string folder, int most, out string[] files)
    {
        files = [];
        try
        {
            files = [.. Directory.EnumerateFiles(folder, "*", Deep).Take(most + 1)];
            return files.Length > most ? ModTrouble.TooMany : ModTrouble.None;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ModTrouble.Unreadable; }
    }

    internal static bool IsFolder(string path) => new DirectoryInfo(path) is { Exists: true } one && (one.Attributes & FileAttributes.ReparsePoint) == 0;
    private static IEnumerable<string> Folders(string path) => Directory.EnumerateDirectories(path, "*", Here).Order(StringComparer.OrdinalIgnoreCase);
}
