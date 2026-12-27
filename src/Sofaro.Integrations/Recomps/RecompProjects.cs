using System.Globalization;
using System.Text.Json;

namespace Sofaro.Integrations.Recomps;

// Title is the dump the port asks for, Name what the game calls itself inside the file.
public sealed record RomNeed(string Title, string Console, long Size, uint Crc32, string Name, string? Note = null);

public sealed record RecompProject(string Repository, string Title, string Console, RomNeed? Rom = null);

// What is known about the projects themselves, from recomps.json inside the program.
public static class RecompProjects
{
    private sealed record Content((string Tag, string Console)[] Consoles, Dictionary<string, RecompProject> Projects);

    private static readonly Lazy<Content> Known = new(Read);

    public static RecompProject? Find(string? repository) =>
        Plain(repository) is { } plain ? Known.Value.Projects.GetValueOrDefault(plain) : null;

    // The console of the original game, from the tags of a launcher's list.
    internal static string? Console(string[] tags) =>
        Known.Value.Consoles.FirstOrDefault(c => tags.Contains(c.Tag, StringComparer.OrdinalIgnoreCase)).Console;

    // "Owner/Name", "https://github.com/owner/name.git" and "owner/name/" are the same project.
    internal static string? Plain(string? repository)
    {
        var plain = repository?.Trim().ToLowerInvariant() ?? "";
        foreach (var start in new[] { "https://", "http://", "www.", "github.com/", "github:" })
            if (plain.StartsWith(start, StringComparison.Ordinal)) plain = plain[start.Length..];
        plain = plain.TrimEnd('/');
        if (plain.EndsWith(".git", StringComparison.Ordinal)) plain = plain[..^4];
        return plain.Contains('/') ? plain : null;
    }

    private static Content Read()
    {
        using var stream = typeof(RecompProjects).Assembly.GetManifestResourceStream("recomps.json")!;
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        return new([.. root.GetProperty("consoles").EnumerateArray().Select(c => (c[0].GetString()!, c[1].GetString()!))],
            root.GetProperty("projects").EnumerateArray().Select(Project).ToDictionary(p => p.Repository, StringComparer.Ordinal));
    }

    private static RecompProject Project(JsonElement project)
    {
        var console = Text(project, "console");
        var rom = project.TryGetProperty("rom", out var need)
            ? new RomNeed(Text(need, "title"), console, need.GetProperty("size").GetInt64(),
                uint.Parse(Text(need, "crc32"), NumberStyles.HexNumber, CultureInfo.InvariantCulture), Text(need, "name"),
                need.TryGetProperty("note", out var note) ? note.GetString() : null)
            : null;
        return new(Text(project, "repository"), Text(project, "title"), console, rom);

        static string Text(JsonElement from, string name) => from.GetProperty(name).GetString()!;
    }
}
