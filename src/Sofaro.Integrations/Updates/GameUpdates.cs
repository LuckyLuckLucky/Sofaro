using System.Globalization;
using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Updates;

// Asks Steam for the news of one game and compares them with its files. Only the app id is sent, no key and no account. The answer is kept for a day, so
// without internet the last one counts.
public sealed class GameUpdates(HttpClient http, TimeProvider clock, string profile)
{
    private sealed record Kept(DateTimeOffset At, PatchNews? Newest, DateOnly? Refused = null, string? Notes = null); // Notes: empty when there are none to read.

    private const int LongestNotes = 6000;
    private const int Most = 20_000; // Files that are looked at.
    // What a game or its player writes while playing says nothing about its version.
    private static readonly HashSet<string> Written = new(StringComparer.OrdinalIgnoreCase) { ".log", ".ini", ".cfg", ".sav", ".save", ".txt", ".json", ".xml", ".dmp", ".mdmp", ".tmp", ".lnk", ".url", ".cache", ".bak", ".pdf", ".png", ".jpg" };
    private static readonly string[] Aside = ["save", "log", "redist", "_commonredist", "cache", "crash", "screenshot", "backup", "mods", "bepinex"];

    private readonly WebSource source = new(http, clock, new("Steam news", ["api.steampowered.com"], TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1), 1, 2 * 1024 * 1024, NoneIsForbidden: true));
    private readonly string file = Path.Combine(profile, "lookup", "updates.json");
    private readonly SemaphoreSlim turn = new(1);
    private Dictionary<uint, Kept>? kept;

    // Null: nothing newer is known. It never throws for the network or the disk.
    public async Task<GameUpdate?> Of(uint app, string folder, bool ask, CancellationToken stop)
    {
        if (Newest(folder, clock.LocalTimeZone, clock.GetUtcNow(), stop) is not { } files) return null;
        await turn.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            kept ??= CacheFile.Read<Dictionary<uint, Kept>>(file) ?? [];
            var old = kept.GetValueOrDefault(app);
            var age = clock.GetUtcNow() - old?.At;
            if (ask && !(age >= TimeSpan.Zero && age < TimeSpan.FromDays(1))) old = await Ask(app, old, stop).ConfigureAwait(false);
            return old?.Newest is { } newest ? UpdateRule.Of([newest with { Patch = true }], files, old.Refused) is { } update ? await WithNotes(app, old, update, ask, stop).ConfigureAwait(false) : null : null;
        }
        finally { turn.Release(); }
    }

    // The player does not want to hear of this one, only of the next.
    public async Task Refuse(uint app, DateOnly update)
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            kept ??= CacheFile.Read<Dictionary<uint, Kept>>(file) ?? [];
            kept[app] = (kept.GetValueOrDefault(app) ?? new(default, null)) with { Refused = update };
            Save();
        }
        finally { turn.Release(); }
    }

    private async Task<Kept?> Ask(uint app, Kept? old, CancellationToken stop)
    {
        var answer = await source.Get(new($"https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid={app}&count=30&maxlength=1&feeds=steam_community_announcements"), stop).ConfigureAwait(false);
        if (answer.Result == WebResult.Later) return old;
        PatchNews[] news = [];
        if (answer.Result == WebResult.Found)
        {
            try { news = Parse(answer.Body); }
            catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentOutOfRangeException or FormatException)
            {
                source.Fail("sent something unreadable");
                return old;
            }
            source.Works();
        }
        // Between much other news the last update can fall out of the list. It was there all the same.
        var newest = UpdateRule.Newest(news) ?? old?.Newest;
        var next = new Kept(clock.GetUtcNow(), newest, old?.Refused, newest == old?.Newest ? old?.Notes : null);
        kept![app] = next;
        Save();
        return next;
    }

    // What the update has changed. Asked only for one that is told of, and once.
    private async Task<GameUpdate> WithNotes(uint app, Kept old, GameUpdate update, bool ask, CancellationToken stop)
    {
        if (old.Notes == null && ask)
        {
            var end = new DateTimeOffset(old.Newest!.Date.AddDays(1), TimeOnly.MinValue, TimeSpan.Zero).ToUnixTimeSeconds();
            var answer = await source.Get(new($"https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid={app}&count=5&maxlength=0&enddate={end}&feeds=steam_community_announcements"), stop).ConfigureAwait(false);
            if (answer.Result == WebResult.Later) return update;
            string text = "";
            try { if (answer.Result == WebResult.Found) text = Text(answer.Body, old.Newest.Title) ?? ""; }
            catch (Exception error) when (error is JsonException or InvalidOperationException) { }
            source.Works();
            kept![app] = old = old with { Notes = text };
            Save();
        }
        return old.Notes is { Length: > 0 } notes ? update with { Notes = notes } : update;
    }

    private static string? Text(byte[] body, string title)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("appnews", out var all) || !all.TryGetProperty("newsitems", out var list)) return null;
        foreach (var one in list.EnumerateArray())
            if (one.TryGetProperty("title", out var name) && Clean(name.GetString() ?? "") == title && one.TryGetProperty("contents", out var text) && text.GetString() is { } said) return PatchText.Plain(said, LongestNotes);
        return null;
    }

    private void Save()
    {
        try { CacheFile.Write(file, kept!); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Asked again next time.
    }

    internal static PatchNews[] Parse(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("appnews", out var all) || !all.TryGetProperty("newsitems", out var list)) return [];
        return [.. list.EnumerateArray().Select(one => new PatchNews(Clean(one.GetProperty("title").GetString() ?? ""), DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(one.GetProperty("date").GetInt64()).UtcDateTime),
            one.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array && tags.EnumerateArray().Any(tag => tag.ValueKind == JsonValueKind.String && tag.GetString() == "patchnotes")))
            .Where(one => one.Title.Length > 0)];
    }

    // It is shown in one line.
    private static string Clean(string title)
    {
        var line = string.Concat(title.Where(sign => !char.IsControl(sign) && CharUnicodeInfo.GetUnicodeCategory(sign) != UnicodeCategory.Format)).Trim();
        return line.Length <= 80 ? line : line[..79].TrimEnd() + "…";
    }

    // From when the newest file of the game itself is. Null: the folder is not there, or nothing in it says anything.
    internal static DateOnly? Newest(string folder, TimeZoneInfo zone, DateTimeOffset now, CancellationToken stop)
    {
        if (folder.Length <= 3) return null;
        DateTime newest = default;
        int seen = 0;
        try
        {
            var rest = new Stack<DirectoryInfo>([new DirectoryInfo(folder)]);
            var own = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            while (rest.TryPop(out var place) && seen < Most)
            {
                stop.ThrowIfCancellationRequested();
                foreach (var one in place.EnumerateFileSystemInfos("*", own))
                {
                    if (one is DirectoryInfo inner)
                    {
                        if (!Aside.Any(name => inner.Name.Contains(name, StringComparison.OrdinalIgnoreCase))) rest.Push(inner);
                        continue;
                    }
                    // A clock that was wrong once.
                    if (++seen > Most || Written.Contains(one.Extension) || one.LastWriteTimeUtc > now.UtcDateTime.AddDays(1)) continue;
                    if (one.LastWriteTimeUtc > newest) newest = one.LastWriteTimeUtc;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        return newest == default ? null : DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(newest, zone));
    }
}
