using System.Globalization;
using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;
using Sofaro.Integrations.Recomps;

namespace Sofaro.Integrations.Updates;

/// <summary>Whether a port has a newer release on GitHub than the one that lies here. After Lumen 1.5 (Recompilations.cs). Only the name of the project is
/// sent. The answer is kept for a day, so without internet the last one counts, and a library with fifty ports stays below the sixty questions an hour
/// that GitHub answers without an account.</summary>
public sealed class PortUpdates(HttpClient http, TimeProvider clock, string profile)
{
    private sealed record Kept(DateTimeOffset At, string? Tag, DateOnly Day, string? Notes = null, string? Refused = null); // Refused: the tag. A second release of the same day is another one.

    private const int LongestNotes = 6000;
    private readonly WebSource source = new(http, clock, new("GitHub releases", ["api.github.com"], TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1), 1, 4 * 1024 * 1024));
    private readonly string file = Path.Combine(profile, "lookup", "port-updates.json");
    private readonly SemaphoreSlim turn = new(1);
    private Dictionary<string, Kept>? kept;

    // Installed is the version that lies here, as its launcher has noted it. Null: nothing newer is known. It never throws for the network or the disk.
    public async Task<GameUpdate?> Of(string project, string installed, bool ask, CancellationToken stop)
    {
        // "owner/name". A project somewhere else is not asked about.
        if (project.Contains(':') || project.Split('/') is not [{ Length: > 0 }, { Length: > 0 }] || !project.All(sign => char.IsAsciiLetterOrDigit(sign) || sign is '/' or '-' or '_' or '.')) return null;
        await turn.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            kept ??= CacheFile.Read<Dictionary<string, Kept>>(file) ?? [];
            var old = kept.GetValueOrDefault(project);
            var age = clock.GetUtcNow() - old?.At;
            if (ask && !(age >= TimeSpan.Zero && age < TimeSpan.FromDays(1))) old = await Ask(project, old, stop).ConfigureAwait(false);
            return old is { Tag: { } tag } && UpdateRule.Newer(tag, installed) && old.Refused != tag ? new(tag, old.Day, old.Day) { Installed = installed, Latest = tag, Notes = old.Notes } : null;
        }
        finally { turn.Release(); }
    }

    // The player does not want to hear of this one, only of the next.
    public async Task Refuse(string project, DateOnly update)
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            kept ??= CacheFile.Read<Dictionary<string, Kept>>(file) ?? [];
            // Another one came in the meantime: the player has not seen that one, so it is told.
            if (kept.GetValueOrDefault(project) is not { Tag: { } tag } one || one.Day != update) return;
            kept[project] = one with { Refused = tag };
            Save();
        }
        finally { turn.Release(); }
    }

    // The newest one that is no trial version. 404: there is none, or no such project any more.
    private async Task<Kept?> Ask(string project, Kept? old, CancellationToken stop)
    {
        var answer = await source.Get(new($"https://api.github.com/repos/{project}/releases/latest"), stop).ConfigureAwait(false);
        if (answer.Result is WebResult.Later or WebResult.Unusable) return old;
        var next = new Kept(clock.GetUtcNow(), null, default, null, old?.Refused);
        if (answer.Result == WebResult.Found)
        {
            try { next = Parse(answer.Body, next); }
            catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                source.Fail("sent something unreadable");
                return old;
            }
        }
        source.Works();
        kept![project] = next;
        Save();
        return next;
    }

    private static Kept Parse(byte[] body, Kept into)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var tag = root.GetProperty("tag_name").GetString()?.Trim();
        var notes = root.TryGetProperty("body", out var text) && text.ValueKind == JsonValueKind.String ? PatchText.Plain(text.GetString()!, LongestNotes) : null;
        return tag is not { Length: > 0 and <= 60 } || tag.Any(char.IsControl) ? into
            : into with { Tag = tag, Day = DateOnly.FromDateTime(DateTimeOffset.Parse(root.GetProperty("published_at").GetString()!, CultureInfo.InvariantCulture).UtcDateTime), Notes = notes is { Length: > 0 } ? notes : null };
    }

    private void Save()
    {
        try { CacheFile.Write(file, kept!); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Asked again next time.
    }

    // The version of a port in this folder: what its launcher has noted, or a file "version.txt" beside it. Null: nobody knows, or the player has told the
    // launcher to stay with this one.
    public static string? Installed(string project, string folder, IEnumerable<RecompPlace> places)
    {
        foreach (var place in places)
            try
            {
                foreach (var port in RecompLists.Read(place))
                    if (port.Repository == project && Same(port.Folder, folder))
                    {
                        if (port.Stays) return null;
                        if (port.Version != null) return port.Version;
                    }
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { }
        foreach (var name in new[] { "version.txt", "VERSION" })
            try
            {
                var said = new FileInfo(Path.Combine(folder, name));
                if (said is { Exists: true, Length: > 0 and < 200 } && File.ReadLines(said.FullName).FirstOrDefault()?.Trim() is { Length: > 0 and <= 40 } line && !line.Any(char.IsControl)) return line;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}
