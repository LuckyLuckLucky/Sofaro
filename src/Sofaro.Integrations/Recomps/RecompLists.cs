using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sofaro.Integrations.Recomps;

// Which list lies in a folder. The order is also the order of preference when two launchers have the same project ready:
// Quiver last, because the folder search leaves its folder out. A copy elsewhere is found by both and joined.
public enum RecompLauncher { RecompLauncher, Longshot, Quiver }

public sealed record RecompPlace(RecompLauncher Launcher, string Folder);

// One line of a list. Game is the original game, Name the project. Program is what the list names, not checked yet.
internal sealed record ListedPort(string Launcher, string? Repository, string? Game, string? Name, string? Console,
    string Folder, string? Program, string[] Arguments)
{
    // The version that lies there, when the list says it. Stays: the player wants no other one.
    public string? Version { get; init; }
    public bool Stays { get; init; }
}

// The lists the launchers keep. The formats follow Lumen 1.5 (Recompilations.cs) and the real files. Only ever read.
internal static partial class RecompLists
{
    private const long Longest = 64 * 1024 * 1024;

    internal static string File(RecompLauncher launcher) => launcher switch
    {
        RecompLauncher.RecompLauncher => "library.json",
        RecompLauncher.Longshot => "builds.json",
        _ => "apps.json"
    };

    internal static string Name(RecompLauncher launcher) => launcher.ToString();

    // Throws for a damaged list, so half a list is never taken for the whole one. A strange line is left out.
    internal static ListedPort[] Read(RecompPlace place)
    {
        using var document = Open(Path.Combine(place.Folder, File(place.Launcher)));
        var root = document.RootElement;
        return place.Launcher switch
        {
            RecompLauncher.RecompLauncher => RecompLauncherList(root),
            RecompLauncher.Longshot => LongshotList(root),
            _ => QuiverList(root, place.Folder)
        };
    }

    // { "installed": { "<id>": { "name", "repo", "path", "exe", "args" } } }
    private static ListedPort[] RecompLauncherList(JsonElement root)
    {
        if (Child(root, "installed") is not { ValueKind: JsonValueKind.Object } installed) throw new JsonException("No list");
        return [.. from app in installed.EnumerateObject()
            let folder = Absolute(Text(app.Value, "path"))
            where folder != null
            select new ListedPort(Name(RecompLauncher.RecompLauncher), RecompProjects.Plain(Text(app.Value, "repo")), null,
                Text(app.Value, "name") ?? Id(app) ?? Path.GetFileName(folder), null, folder, Text(app.Value, "exe"), Split(Text(app.Value, "args")))
                { Version = Text(app.Value, "version") ?? Text(app.Value, "tag"), Stays = Child(app.Value, "pinned") is { ValueKind: JsonValueKind.True } }];
    }

    // { "builds": [ { "folder", "default" } ] }, all of the same project. The default one counts, else the newest.
    private static ListedPort[] LongshotList(JsonElement root)
    {
        if (Child(root, "builds") is not { ValueKind: JsonValueKind.Array } list) throw new JsonException("No list");
        var builds = list.EnumerateArray().Where(b => Absolute(Text(b, "folder")) != null).ToArray();
        if (builds.Length == 0) return [];
        var build = builds.FirstOrDefault(b => Child(b, "default") is { ValueKind: JsonValueKind.True }, builds[^1]);
        return [new(Name(RecompLauncher.Longshot), "forgejo:git.magicbean.dev/magicbeandev/longshot", null, "Longshot", null,
            Absolute(Text(build, "folder"))!, "Longshot.exe", [])];
    }

    // { "apps": [ { "name", "project", "folderName", "installPath", "repository", "tags" } ] }. It lists every project that
    // was ever added, installed or not, and names no program.
    private static ListedPort[] QuiverList(JsonElement root, string place)
    {
        if (Child(root, "apps") is not { ValueKind: JsonValueKind.Array } apps) throw new JsonException("No list");
        List<ListedPort> found = [];
        foreach (var app in apps.EnumerateArray())
        {
            var name = Text(app, "folderName");
            // A plain folder name. Anything else could lead out of the launcher's folder.
            var own = name == null || name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0 ? null : Path.Combine(place, "Apps", name);
            var chosen = Absolute(Text(app, "installPath"));
            var folder = chosen != null && (own == null || Directory.Exists(chosen) || !Directory.Exists(own)) ? chosen : own;
            if (folder == null) continue;
            string[] tags = Child(app, "tags") is { ValueKind: JsonValueKind.Array } list
                ? [.. list.EnumerateArray().Select(String).OfType<string>()] : [];
            found.Add(new(Name(RecompLauncher.Quiver), RecompProjects.Plain(Text(app, "repository")), Text(app, "name"), Text(app, "project"),
                RecompProjects.Console(tags), folder, null, []) { Stays = Text(app, "preferredVersion") != null });
        }
        return [.. found];
    }

    // A port can bring recomplauncher.json, which names its program. It wins over the lists, as in the folder search,
    // so both sources start the same thing.
    internal static (string[] Programs, string[] Arguments)? OfPort(string folder)
    {
        var file = Path.Combine(folder, "recomplauncher.json");
        if (!System.IO.File.Exists(file)) return null;
        try
        {
            using var document = Open(file);
            if (Child(document.RootElement, "start") is not { } start) return null;
            var arguments = Texts(start, "args");
            // {config} and {input:...} are known only to that launcher. Without them the port asks by itself.
            return (Texts(start, "program"), arguments.Any(a => a.Contains('{')) ? [] : arguments);
        }
        catch (JsonException) { return null; }
    }

    // The launcher may be running and writing. Reading must not be in its way.
    private static JsonDocument Open(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > Longest) throw new JsonException("Too long");
        return JsonDocument.Parse(stream);
    }

    // A text with half a character in it throws as soon as it is looked at. It counts as not there, so only its own port suffers.
    private static T? Whole<T>(Func<T?> read)
    {
        try { return read(); }
        catch (InvalidOperationException) { return default; }
    }

    private static JsonElement? Child(JsonElement from, string name) => from.ValueKind != JsonValueKind.Object ? null
        : Whole<JsonElement?>(() => from.TryGetProperty(name, out var value) ? value : null);

    private static string? String(JsonElement value) => value.ValueKind == JsonValueKind.String ? Whole(value.GetString) : null;

    private static string? Id(JsonProperty app) => Whole(() => app.Name);

    private static string? Text(JsonElement from, string name) =>
        Child(from, name) is { } value && String(value)?.Trim() is { Length: > 0 } text && !text.Contains('\0')
            ? text : null;

    private static string[] Texts(JsonElement from, string name) => Child(from, name) is { ValueKind: JsonValueKind.Array } list
        ? [.. list.EnumerateArray().Select(String).OfType<string>().Where(v => !v.Contains('\0'))] : [];

    private static string? Absolute(string? path) => path != null && Path.IsPathFullyQualified(path)
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) : null;

    // One line for the command line, the quotes keep parts together.
    private static string[] Split(string? line) => [.. Argument().Matches(line ?? "").Select(part => part.Value.Replace("\"", ""))];

    [GeneratedRegex("""(?:"[^"]*"|[^\s"])+""")]
    private static partial Regex Argument();
}
