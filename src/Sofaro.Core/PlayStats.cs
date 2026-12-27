namespace Sofaro.Core;

// One session. Length is what was really played, never more than the time between the two. About: nobody saw every minute of it,
// for example because the PC slept or another program was in front, so its days are worked out and not measured.
public readonly record struct PlaySpan(string Game, DateTimeOffset Start, DateTimeOffset End, TimeSpan Length)
{
    public bool About => Length < End - Start;
}

public enum PlayRange { Week, Month, Year, All }

// From is the first day it stands for.
public readonly record struct PlayBar(DateOnly From, TimeSpan Time);

// Undated are hours that came without a day. They are in Total and Most, and in no bar. About: at least one part is worked out.
public sealed record PlayPeriod(PlayRange Range, DateOnly From, TimeSpan Total, PlayBar[] Bars, (string Game, TimeSpan Time)[] Most,
    PlaySpan? Longest, int Games, int Days, TimeSpan Undated, bool About);

/// <summary>What was played, how long and when. The days are those of the player: a session over midnight belongs to both.</summary>
public static class PlayStats
{
    public const int MostGames = 5, MostYears = 12;

    // Sessions from before Sofaro, for hours that had no day so far. They only say when: a game never gets more hours by them than it has. So the newest
    // count, as far as its hours go. What nobody wrote down a day for stays without one.
    public static (PlaySpan[] Dated, Dictionary<string, TimeSpan> Undated) Place(IEnumerable<PlaySpan> old, IReadOnlyDictionary<string, TimeSpan> undated)
    {
        var left = new Dictionary<string, TimeSpan>(undated, StringComparer.Ordinal);
        List<PlaySpan> dated = [];
        foreach (var session in old.Where(one => one.Length > TimeSpan.Zero).OrderByDescending(one => one.Start))
        {
            if (left.GetValueOrDefault(session.Game) is not { Ticks: > 0 } room) continue;
            var length = session.Length < room ? session.Length : room;
            dated.Add(session with { Length = length, End = session.Start + length });
            left[session.Game] = room - length;
        }
        dated.Reverse();
        return ([.. dated], left);
    }

    // Undated: hours per game from before Sofaro. They count only for "all".
    public static PlayPeriod Of(PlayRange range, IEnumerable<PlaySpan> sessions, DateTimeOffset now, TimeZoneInfo zone,
        IReadOnlyDictionary<string, TimeSpan>? undated = null)
    {
        var today = Day(now, zone);
        // The week begins on Monday.
        var from = range switch
        {
            PlayRange.Week => today.AddDays(-(((int)today.DayOfWeek + 6) % 7)),
            PlayRange.Month => new(today.Year, today.Month, 1),
            PlayRange.Year => new(today.Year, 1, 1),
            _ => DateOnly.MinValue
        };
        var days = new Dictionary<DateOnly, TimeSpan>();
        var games = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        PlaySpan? longest = null;
        bool about = false;
        foreach (var session in sessions)
        {
            if (session.Length <= TimeSpan.Zero) continue;
            var counted = TimeSpan.Zero;
            foreach (var (day, time) in Slices(session, zone))
            {
                // A day in the future comes from a wrong clock. Its hours were played all the same, and "all" shows them.
                if (range != PlayRange.All && (day < from || day > today)) continue;
                days[day] = days.GetValueOrDefault(day) + time;
                counted += time;
            }
            if (counted == TimeSpan.Zero) continue;
            games[session.Game] = games.GetValueOrDefault(session.Game) + counted;
            about |= session.About;
            // Only its part inside of the range. More than was played in all would look like a mistake.
            if (longest == null || counted > longest.Value.Length)
                longest = counted == session.Length || range == PlayRange.All || Day(session.Start, zone) >= from ? session with { Length = counted } : session with { Start = Begin(from, zone), Length = counted };
        }
        var total = Sum(games.Values);
        var without = TimeSpan.Zero;
        if (range == PlayRange.All && undated != null)
            foreach (var (game, time) in undated.Where(one => one.Value > TimeSpan.Zero))
            {
                games[game] = games.GetValueOrDefault(game) + time;
                without += time;
            }
        var first = range == PlayRange.All ? days.Count == 0 || days.Keys.Min() > today ? today : days.Keys.Min() : from;
        return new(range, first, total + without, Bars(range, first, today, days),
            [.. games.OrderByDescending(one => one.Value).ThenBy(one => one.Key, StringComparer.Ordinal).Take(MostGames).Select(one => (one.Key, one.Value))],
            longest, games.Count, days.Count, without, about);
    }

    // Days for a week and a month, months for a year, years for everything. Those to come are there too, or the picture would change every day.
    private static PlayBar[] Bars(PlayRange range, DateOnly from, DateOnly today, Dictionary<DateOnly, TimeSpan> days)
    {
        DateOnly[] begins = range switch
        {
            PlayRange.Week => [.. Enumerable.Range(0, 7).Select(from.AddDays)],
            PlayRange.Month => [.. Enumerable.Range(0, DateTime.DaysInMonth(from.Year, from.Month)).Select(from.AddDays)],
            PlayRange.Year => [.. Enumerable.Range(0, 12).Select(from.AddMonths)],
            _ => Years()
        };
        var bars = new TimeSpan[begins.Length];
        foreach (var (day, time) in days)
        {
            int at = Array.FindLastIndex(begins, begin => begin <= day);
            // Older than the first bar: the oldest years share one. A year to come is one of a wrong clock and stands in this one.
            bars[Math.Max(0, at)] += time;
        }
        return [.. begins.Select((begin, i) => new PlayBar(begin, bars[i]))];

        DateOnly[] Years()
        {
            int first = Math.Max(from.Year, today.Year - MostYears + 1);
            return [.. Enumerable.Range(first, today.Year - first + 1).Select(year => new DateOnly(year, 1, 1))];
        }
    }

    // The parts of a session on each day of the player, together exactly its length. What was not played is spread evenly.
    public static IEnumerable<(DateOnly Day, TimeSpan Time)> Slices(PlaySpan session, TimeZoneInfo zone)
    {
        var span = session.End - session.Start;
        var length = session.Length < span ? session.Length : span;
        if (length <= TimeSpan.Zero) yield break;
        var (at, given) = (session.Start, TimeSpan.Zero);
        while (true)
        {
            var day = Day(at, zone);
            // The end of a day is the beginning of the next one, not 24 hours later: two days a year are shorter or longer.
            var next = day == DateOnly.MaxValue ? session.End : Begin(day.AddDays(1), zone);
            if (next >= session.End || next <= at)
            {
                yield return (day, length - given); // The rest, so that no tick is lost.
                yield break;
            }
            var part = new TimeSpan((long)((next - at).Ticks / (double)span.Ticks * length.Ticks));
            given += part;
            if (part > TimeSpan.Zero) yield return (day, part);
            at = next;
        }
    }

    private static DateOnly Day(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    // In some countries the clock is changed at midnight. A midnight that does not exist is the first moment after it,
    // and of one that comes twice the first counts.
    private static DateTimeOffset Begin(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(15);
        return new(midnight, zone.IsAmbiguousTime(midnight) ? zone.GetAmbiguousTimeOffsets(midnight).Max() : zone.GetUtcOffset(midnight));
    }

    private static TimeSpan Sum(IEnumerable<TimeSpan> times) => new(times.Sum(time => time.Ticks));
}
