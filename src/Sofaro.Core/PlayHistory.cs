using System.Globalization;

namespace Sofaro.Core;

// What the session log knows about one game. Last is the newest session and Length its duration.
// Total and Length are empty when no duration was measured. Last is empty only for hours an earlier launcher counted without a date.
public readonly record struct PlayTime(TimeSpan? Total, DateTimeOffset? Last, TimeSpan? Length)
{
    // Adds what was played before Sofaro. It is no session, so it never has a length of its own.
    // Now: a date after it comes from a wrong clock (PlayHistory.Later).
    public static PlayTime? With(PlayTime? played, PlayTime? before, DateTimeOffset? now = null)
    {
        if (before is not { } old || old is { Total: null, Last: null }) return played;
        if (played is not { } own) return old with { Length = null };
        var total = own.Total == null && old.Total == null ? (TimeSpan?)null : (own.Total ?? TimeSpan.Zero) + (old.Total ?? TimeSpan.Zero);
        return PlayHistory.Newer(old, own, now) ? new(total, old.Last, null) : own with { Total = total };
    }
}

public sealed class PlayHistory
{
    private readonly HashSet<Guid> runs = [];
    private readonly Dictionary<string, PlayTime> games = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<DateTimeOffset>> ran = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Games => games.Keys;

    // It grows with every session, so it says whether something new came.
    public int Sessions => runs.Count;

    // The last time the game really ran. A session that ended at once was a start that failed.
    public DateTimeOffset? Ran(string game, DateTimeOffset now) =>
        ran.TryGetValue(game, out var days) ? days.Aggregate((DateTimeOffset?)null, (last, day) => Later(last, day, now)) : null;

    // A day in the future comes from a wrong clock. It counts only when nothing else is known, or the game would keep it for years.
    public static DateTimeOffset? Later(DateTimeOffset? one, DateTimeOffset? other, DateTimeOffset now)
    {
        if (one == null || other == null) return one ?? other;
        return one > now == other > now ? one > other ? one : other : one > now ? other : one;
    }

    internal static bool Newer(PlayTime one, PlayTime other, DateTimeOffset? now) => one.Last != other.Last && Later(one.Last, other.Last, now ?? DateTimeOffset.MaxValue) == one.Last;

    public PlayTime? Of(string game) => games.TryGetValue(game, out var time) ? time : null;

    // Joined games count as one: all their hours, and the newest session of any of them.
    public PlayTime? Of(IEnumerable<string> joined, DateTimeOffset? now = null)
    {
        PlayTime? all = null;
        foreach (var game in joined)
        {
            if (Of(game) is not { } time) continue;
            if (all is not { } sum) all = time;
            else
            {
                var total = sum.Total == null && time.Total == null ? (TimeSpan?)null : (sum.Total ?? TimeSpan.Zero) + (time.Total ?? TimeSpan.Zero);
                all = (Newer(time, sum, now) ? time : sum) with { Total = total };
            }
        }
        return all;
    }

    // The log can repeat a run, and its files are not read in the order of time.
    public void Add(Guid run, string game, DateTimeOffset start, DateTimeOffset end, double durationMs, bool estimated)
    {
        if (!runs.Add(run)) return;
        // An estimated end is the moment Sofaro came back after a crash. Its hours were not played.
        var date = estimated ? start : end;
        TimeSpan? length = estimated ? null : Length(start, end, durationMs);
        if (length == null || length >= PlayTexts.AtOnce)
        {
            if (!ran.TryGetValue(game, out var days)) ran[game] = days = [];
            days.Add(date);
        }
        if (!games.TryGetValue(game, out var old))
        {
            games[game] = new(length, date, length);
            return;
        }
        var total = length is { } more ? (old.Total ?? TimeSpan.Zero) + more : old.Total;
        games[game] = date >= old.Last ? new(total, date, length) : old with { Total = total };
    }

    internal static TimeSpan Length(DateTimeOffset start, DateTimeOffset end, double ms)
    {
        var span = end > start ? end - start : TimeSpan.Zero;
        return ms >= span.TotalMilliseconds ? span : TimeSpan.FromMilliseconds(Math.Max(0, ms));
    }
}

public static class PlayTexts
{
    internal static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(10);

    // The player would only land on home again and not know why. An emulator that cannot run a file often just closes,
    // and only an error of Windows says more than that.
    public static string? EndedAtOnce(bool emulated, string? console, int? code, TimeSpan ran) => ran >= AtOnce ? null
        : !emulated || code < 0 ? ExitReasons.Of(code)
        : console == "Arcade" ? "It closed right after the start. The file may be another version, or its disk file is missing."
        : "It closed right after the start. The emulator may not be able to run this file.";

    // How long a game takes. Minutes, and only short games show them.
    public static string? Takes(int? main, int? everything)
    {
        static string Time(int minutes) => minutes < 60 ? $"{minutes} min" : $"{(minutes + 30) / 60} h";
        string?[] parts = [main is { } a ? "Main story " + Time(a) : null, everything is { } b && (main is not { } c || Time(b) != Time(c)) ? "Everything " + Time(b) : null];
        return parts.OfType<string>().ToArray() is { Length: > 0 } known ? string.Join(" · ", known) : null;
    }

    public static string Facts(PlayTime? played, DateTimeOffset now, TimeZoneInfo zone) => played is { } time
        ? Total(time.Total) + (time.Last is { } last ? $", last time {Day(last, now, zone)}" : "")
        : "Not played yet";

    public static string? LastSession(PlayTime? played, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (played is not { Last: { } last } time) return null;
        var day = Day(last, now, zone);
        day = char.ToUpperInvariant(day[0]) + day[1..];
        return time.Length is { } length ? $"{day}, {Short(length)}" : day;
    }

    private static string Total(TimeSpan? total) => total switch
    {
        null => "Played",
        { TotalMinutes: < 1 } => "Less than a minute played",
        { TotalMinutes: < 2 } => "1 minute played",
        { TotalHours: < 1 } t => $"{t.Minutes} minutes played",
        { TotalHours: < 10 } t => $"{Short(t)} played",
        { } t => $"{Hours(t)} hours played"
    };

    // Right after a game. The hours in all are left out when this was the first time.
    public static string After(TimeSpan session, TimeSpan? total) =>
        $"{Short(session)} played" + (total is { } all && all - session >= TimeSpan.FromMinutes(1) ? $" · {Length(all)} in all" : "");

    // For a list of times.
    public static string Length(TimeSpan time) => time.TotalHours >= 10 ? $"{Hours(time)} h" : Short(time);

    private static string Short(TimeSpan time) => time switch
    {
        { TotalMinutes: < 1 } => "less than a minute",
        { TotalHours: < 1 } => $"{time.Minutes} min",
        { Minutes: 0 } => $"{Hours(time)} h",
        _ => $"{Hours(time)} h {time.Minutes} min"
    };

    private static string Hours(TimeSpan time) => Math.Floor(time.TotalHours).ToString("N0", CultureInfo.InvariantCulture);

    internal static string Day(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var day = TimeZoneInfo.ConvertTime(at, zone).Date;
        return (TimeZoneInfo.ConvertTime(now, zone).Date - day).Days switch
        {
            <= 0 => "today", // A date in the future comes from a wrong clock.
            1 => "yesterday",
            <= 6 and var days => $"{days} days ago",
            _ => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture)
        };
    }
}
