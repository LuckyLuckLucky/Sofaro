using System.Text.Json;

namespace Sofaro.Integrations.Lumen;

// Where Playnite keeps its data on this PC. Data holds its settings, Library its games, Lumen what Lumen wrote.
public sealed record PlayniteFolder(string Data, string Library, bool HasLumen)
{
    internal const string LumenId = "7c1f2a8e-4d3b-4b6a-9e2f-5a8c3d1e0b47";

    // Lumen and the extension for videos keep one per entry here. Null when there is none.
    public string? Trailer(string entry) => Path.Combine(Data, "ExtraMetadata", "games", entry, "VideoTrailer.mp4") is var file && File.Exists(file) ? file : null;

    public string? Logo(string entry) => Path.Combine(Data, "ExtraMetadata", "games", entry, "Logo.png") is var file && File.Exists(file) ? file : null;

    // Null: an address of the internet, a path to another place, or gone.
    public string? Picture(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains(':') || path.StartsWith('\\') || path.StartsWith('/')) return null;
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Pictures)) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(Path.Combine(root, path)) is var file && file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(file) ? file : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException) { return null; }
    }

    // Lumen made a video out of pictures for games without a trailer, and wrote down which. Those are no trailers.
    public IReadOnlySet<string> Clips()
    {
        try { return File.ReadLines(Path.Combine(Lumen, "trailer-bilderclip.txt")).Select(line => line.Trim()).Where(line => line.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new HashSet<string>(); }
    }

    // The first of each kind. Several entries of Playnite can be one game here.
    public (string? Trailer, string? Clip) Videos(IEnumerable<string> entries, IReadOnlySet<string> clips)
    {
        var files = entries.Select(entry => (File: Trailer(entry), Clip: clips.Contains(entry))).Where(one => one.File != null).ToArray();
        return (files.FirstOrDefault(one => !one.Clip).File, files.FirstOrDefault(one => one.Clip).File);
    }

    public string Pictures => Path.Combine(Library, "files");
    internal string Lumen => Path.Combine(Data, "ExtensionsData", LumenId);

    // Where Lumen has the music of the player, by its own rules. Null when it says nothing. Its settings hold more, only these are taken out.
    public string? Music() => Folder("Music", "Musik");

    // The same for its 3D models.
    public string? Models() => Folder("Models", "Modelle");

    private string? Folder(string name, string german)
    {
        try
        {
            using var settings = JsonDocument.Parse(OtherFile.Read(Path.Combine(Lumen, "hub-einstellungen.json")));
            var root = settings.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var home = Text(root, "LumenFolder") ?? @"C:\Lumen";
            var own = root.TryGetProperty("Folders", out var folders) && folders.ValueKind == JsonValueKind.Object ? Text(folders, name) : null;
            var path = own?.Replace("%LUMEN%", home, StringComparison.OrdinalIgnoreCase) is { } named ? Environment.ExpandEnvironmentVariables(named)
                : Path.Combine(home, root.TryGetProperty("LegacyFolderNames", out var old) && old.ValueKind == JsonValueKind.True ? german : name);
            return Path.IsPathFullyQualified(path) ? path : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }

        static string? Text(JsonElement from, string name) =>
            from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;
    }

    // Null when there is no Playnite with a library. AppData is the roaming folder of the user, program the folder
    // Playnite is installed in, if known. A Playnite without its uninstaller is portable and keeps everything beside itself.
    public static PlayniteFolder? Find(string appData, string? program)
    {
        bool portable = program != null && File.Exists(Path.Combine(program, "config.json")) && !File.Exists(Path.Combine(program, "unins000.exe"));
        var data = portable ? program! : Path.Combine(appData, "Playnite");
        var library = Setting(data) switch
        {
            null or "" => Path.Combine(data, "library"),
            var path when path.Contains("{PlayniteDir}", StringComparison.OrdinalIgnoreCase) =>
                program == null ? null : path.Replace("{PlayniteDir}", program, StringComparison.OrdinalIgnoreCase),
            var path => path.Replace("%AppData%", appData, StringComparison.OrdinalIgnoreCase)
        };
        if (library == null || !Path.IsPathFullyQualified(library) || !File.Exists(Path.Combine(library, "games.db"))) return null;
        var folder = new PlayniteFolder(data, library, false);
        return folder with { HasLumen = Directory.Exists(folder.Lumen) };
    }

    // Playnite's settings hold much more. Only this one value is taken out. If they are there and cannot be read, nobody knows
    // where the library is, and in the usual place an old one may lie: the answer is then no path at all.
    private static string? Setting(string data)
    {
        if (!File.Exists(Path.Combine(data, "config.json"))) return null;
        try
        {
            using var config = JsonDocument.Parse(OtherFile.Read(Path.Combine(data, "config.json")));
            return config.RootElement.ValueKind == JsonValueKind.Object && config.RootElement.TryGetProperty("DatabasePath", out var path) &&
                path.ValueKind == JsonValueKind.String ? path.GetString() : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return "?"; }
    }
}

// The only way this folder opens a file of another program: for reading, without locking anybody out.
internal static class OtherFile
{
    public static Stream Open(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static byte[] Read(string path)
    {
        using var file = Open(path);
        using var content = new MemoryStream();
        file.CopyTo(content);
        // .NET Framework writes a mark in front of UTF-8, and the JSON reader does not accept it.
        var bytes = content.ToArray();
        return bytes.AsSpan().StartsWith("\uFEFF"u8) ? bytes[3..] : bytes;
    }
}
