using System.Text;
using Sofaro.Core;

namespace Sofaro.Application.Saves;

// Where a PC game keeps its saves outside of its folder. Three sources, the exact ones first:
// what a Unity game says about itself, and Ludusavi's list (MIT, data of PCGamingWiki) if it lies on this PC.
// It only names folders and never opens a save.
public sealed class KnownSavePlaces(Func<string, string?>? variable = null, string? list = null) : IExtraSavePlaces
{
    private static readonly string[] Unity = ["*.log", "output.txt", "output_log.txt", "Unity/**", "Crashes/**"];
    private readonly Func<string, string?> variable = SavePlaces.Variables(variable);
    private readonly SavePlaces table = new(variable);

    public ExtraSavePlaces Find(SaveGame game, CancellationToken stop)
    {
        if (table.Emulator(game) != null || game.Content != null || !Path.IsPathFullyQualified(game.Folder)) return new([]);
        var home = Root(game.Folder, game.Program);
        List<SavePlace> places = [.. FromUnity(home)];
        var file = list ?? (Known("APPDATA") is { } data ? Path.Combine(data, "ludusavi", "manifest.yaml") : null);
        if (file == null || !File.Exists(file)) return new([.. places]);
        try { places.AddRange(FromList(game, home, file, stop)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new([.. places], $"The list of save folders cannot be read: {error.Message}"); }
        return new([.. places]);
    }

    private string? Known(string name) => variable(name) is { Length: > 0 } folder && Path.IsPathFullyQualified(folder) ? Path.GetFullPath(folder) : null;

    // Copied games often lie one folder deeper, sometimes beside others: "balatro-768/Balatro", "Steamworks Shared".
    private static string Root(string folder, string program)
    {
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var inner = new DirectoryInfo(folder).GetFileSystemInfos();
                if (inner.Any(entry => entry is not DirectoryInfo)) break;
                var next = inner.FirstOrDefault(entry => entry.LinkTarget == null && SaveNames.Below(entry.FullName, program)) ?? (inner is [{ LinkTarget: null } only] ? only : null);
                if (next == null) break;
                folder = next.FullName;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return folder;
    }

    // Unity writes maker and name of the game into app.info, and its folder is named after both.
    // A launcher beside the game can be made with Unity too. Each has a key of its own, or one would hide the other. The key depends
    // on nothing else, not on their number and not on the program that is started: a restore goes by it, and an update can bring
    // or take a launcher.
    private IEnumerable<SavePlace> FromUnity(string home)
    {
        if (Known("HOME") is not { } user) yield break;
        string[] infos;
        try { infos = [.. Directory.EnumerateDirectories(home, "*_Data").Select(data => Path.Combine(data, "app.info")).Where(File.Exists)]; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var info in infos)
        {
            string[] lines;
            try { lines = File.ReadAllLines(info); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            if (lines is not [var maker, var name, ..] || !SaveNames.Safe(maker = maker.Trim()) || !SaveNames.Safe(name = name.Trim()) || maker.Contains('/') || name.Contains('/')) continue;
            yield return new($"unity/{maker}/{name}".ToLowerInvariant(), Path.Combine(user, "AppData", "LocalLow", maker, name), "named by the game itself") { Except = Unity };
        }
    }

    private sealed class Entry(string title)
    {
        internal readonly string Title = title;
        internal readonly List<string> Folders = [], Paths = [], SteamIds = [];
        internal bool Alias;
    }

    // Names of folders that say nothing about the game in them.
    private static readonly HashSet<string> Everyday = ["BUILD", "BUILDS", "WIN32", "WIN64", "WINDOWS", "WINDOWSNOEDITOR", "RELEASE", "DEBUG", "BINARIES", "GAMES", "GAMEDATA", "CONTENT", "PORTABLE", "PROGRAM", "LAUNCHER"];

    // The best proof that fits exactly one entry: the Steam id, the title, the name of the folder.
    // The id lies in the folder of a copied game, and it can be the one of another game. Then it proves nothing.
    private IEnumerable<SavePlace> FromList(SaveGame game, string home, string file, CancellationToken stop)
    {
        string title = Plain(game.Title), folder = Plain(Path.GetFileName(home));
        List<Entry> byId = [], byTitle = [], byFolder = [];
        bool wrong = false;
        foreach (var entry in Read(file, stop))
        {
            // Only another name for an entry that is in the list too.
            if (entry.Alias) continue;
            if (game.AppId != null && entry.SteamIds.Contains(game.AppId))
            {
                if (NameKey.Fits(game.Title, entry.Title) || NameKey.Fits(Path.GetFileName(home), entry.Title)) byId.Add(entry);
                else wrong = true;
            }
            else if (title.Length > 0 && Named(entry, title)) byTitle.Add(entry);
            else if (folder.Length >= 5 && !Everyday.Contains(folder) && (Named(entry, folder) || entry.Folders.Any(f => Plain(f) == folder))) byFolder.Add(entry);
        }
        // Several entries for one title say nothing about which game this is.
        var found = byId.Count > 0 ? byId : byTitle.Count > 0 ? byTitle : byFolder;
        if (found is not [var only]) return [];
        // Another Steam id is another game, whatever its name. A restore would write into the folder of that one.
        return byId.Count == 0 && game.AppId != null && !wrong && only.SteamIds.Count > 0 ? [] : Places(wrong ? game with { AppId = null } : game, home, only);
    }

    // The list tells games of one name apart by an addition: "Alone in the Dark (2008)". The player's title rarely has it.
    private static bool Named(Entry entry, string name)
    {
        if (Plain(entry.Title) == name) return true;
        var bare = entry.Title.TrimEnd();
        while (bare.EndsWith(')') && bare.LastIndexOf('(') is > 0 and var at) bare = bare[..at].TrimEnd();
        return Plain(bare) == name;
    }

    private static string Plain(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private IEnumerable<SavePlace> Places(SaveGame game, string home, Entry entry)
    {
        List<(string Key, string Folder, string Only)> parts = [];
        foreach (var path in entry.Paths)
        {
            if (Start(path) is not var (root, rest) || rest.Length == 0) continue;
            string[] names = [.. rest.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(name => name.Replace("<storeUserId>", "*"))];
            // The list comes from outside. No part of it may lead out of the folder it names: Windows also takes "\\" as the end of
            // a part, "C:" as another drive and ".. " as "..".
            if (names.Length == 0 || names.Any(name => name.IndexOfAny(['<', '\\', ':']) >= 0 || name.TrimEnd('.', ' ').Length == 0)) continue;
            int wild = Array.FindIndex(names, name => name.Contains('*') || name.Contains('?'));
            // "#" would mean a digit in a pattern.
            var full = Path.Combine([root, .. names]);
            if (wild < 0 && !File.Exists(full) && (Directory.Exists(full) || Path.GetExtension(names[^1]).Length is 0 or > 5))
            {
                // Another key than a file has: whichever it was, a restore never mixes them up.
                yield return new($"list/folder:{path.ToLowerInvariant()}", full, "Ludusavi's list");
                continue;
            }
            if (wild < 0) wild = names.Length - 1;
            // A search through a whole folder of the user is no place for saves.
            if (wild == 0 && names[0].Contains("**")) continue;
            var below = string.Join('/', names[wild..]).Replace('#', '?');
            parts.Add((string.Join('/', path.Split('/').Take(path.Split('/').Length - (names.Length - wild))).ToLowerInvariant(), Path.Combine([root, .. names[..wild]]), below));
        }
        foreach (var group in parts.GroupBy(part => (part.Key, part.Folder)))
            yield return new($"list/files:{group.Key.Key}", group.Key.Folder, "Ludusavi's list", Only: [.. group.SelectMany(part => new[] { part.Only, part.Only + "/**" }).Distinct()]);

        (string Root, string Below)? Start(string path)
        {
            int end = path.IndexOf('>');
            if (path[0] != '<' || end < 0) return null;
            var rest = path[(end + 1)..].TrimStart('/');
            var root = path[..(end + 1)] switch
            {
                "<base>" => home,
                "<home>" => Known("HOME"),
                "<winAppData>" => Known("APPDATA"),
                "<winLocalAppData>" => Known("LOCALAPPDATA"),
                "<winLocalAppDataLow>" => Known("HOME") is { } user ? Path.Combine(user, "AppData", "LocalLow") : null,
                "<winDocuments>" => Known("DOCUMENTS"),
                "<winPublic>" => Known("PUBLIC"),
                "<winProgramData>" => Known("PROGRAMDATA"),
                // Steam's own folder, only for a game that lies in it.
                "<root>" => Path.GetDirectoryName(home) is { } common && Path.GetFileName(common).Equals("common", StringComparison.OrdinalIgnoreCase) &&
                    Path.GetDirectoryName(common) is { } apps && Path.GetFileName(apps).Equals("steamapps", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(apps) : null,
                _ => null
            };
            return root == null ? null : (root, rest.Replace("<storeGameId>", game.AppId ?? "<storeGameId>"));
        }
    }

    // Reads the file once from start to end and keeps nothing of it: 17 MB would stay in memory for the few games that need it.
    // Only the form Ludusavi writes: two spaces for each step, one value per line.
    private static IEnumerable<Entry> Read(string file, CancellationToken stop)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
        Entry? entry = null;
        string part = "", field = "";
        string? path = null;
        bool save = false, elsewhere = false, here = false;
        string? os = null, store = null;
        bool condition = false;
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            if ((++count & 0xFFF) == 0) stop.ThrowIfCancellationRequested();
            var text = line.TrimStart(' ');
            int depth = line.Length - text.Length;
            if (text.Length == 0 || text[0] == '#') continue;
            if (depth == 0)
            {
                Done();
                if (entry != null) yield return entry;
                entry = text.EndsWith(':') || text.EndsWith("{}") ? new(Name(text)) : null;
                part = "";
                continue;
            }
            if (entry == null) continue;
            if (depth == 2)
            {
                Done();
                part = Name(text);
                if (part == "alias" || part.StartsWith("alias:")) entry.Alias = true;
            }
            else if (depth == 4)
            {
                Done();
                if (part == "files") path = Name(text);
                else if (part == "installDir") entry.Folders.Add(Name(text));
                else if (part == "steam" && Name(text) == "id") entry.SteamIds.Add(text[(text.IndexOf(':') + 1)..].Trim());
                else if (part == "id") field = Name(text);
            }
            // Demos and other editions of the same game.
            else if (part == "id" && field == "steamExtra" && text.StartsWith("- ")) entry.SteamIds.Add(text[2..].Trim());
            else if (path == null) continue;
            else if (depth == 6) (_, field) = (Condition(), Name(text));
            else if (field == "tags") save |= text == "- save";
            else if (field == "when")
            {
                if (text.StartsWith("- "))
                {
                    Condition();
                    condition = true;
                    text = text[2..];
                }
                if (text.StartsWith("os:")) os = text[3..].Trim();
                else if (text.StartsWith("store:")) store = text[6..].Trim();
            }
        }
        Done();
        if (entry != null) yield return entry;

        // One of the conditions has to fit, or there is none. The version of Microsoft's store keeps its saves in a way of its own.
        bool Condition()
        {
            if (condition)
            {
                if (os is null or "windows" && store != "microsoft") here = true;
                else elsewhere = true;
            }
            (condition, os, store) = (false, null, null);
            return here;
        }

        void Done()
        {
            Condition();
            if (path != null && save && (here || !elsewhere)) entry!.Paths.Add(path);
            (path, field, save, here, elsewhere) = (null, "", false, false, false);
        }
    }

    // The key of a line, without its quotes.
    private static string Name(string text)
    {
        if (text[0] is not ('"' or '\'')) return text.IndexOf(": ", StringComparison.Ordinal) is > 0 and var at ? text[..at] : text.TrimEnd(':');
        char quote = text[0];
        var name = new StringBuilder();
        for (int i = 1; i < text.Length; i++)
        {
            if (text[i] == quote)
            {
                if (quote == '"' || i + 1 == text.Length || text[i + 1] != quote) break;
                i++; // Two of them are one.
            }
            else if (quote == '"' && text[i] == '\\' && i + 1 < text.Length) i++;
            name.Append(text[i]);
        }
        return name.ToString();
    }
}
