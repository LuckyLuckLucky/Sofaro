using System.Globalization;

namespace Sofaro.Core;

public enum ChapterKind { Time, Achievements, About, Update, Here, Alike }

// One theme below the first view of the details, a whole screen for each. Big is the one thing to see at once, Under the sentence below it.
public sealed record GameChapter(ChapterKind Kind, string Heading, string? Big, string? Under, (string Label, string Value)[] Rows)
{
    public (string Label, float Part)[] Bars { get; init; } = [];
    public float? Part { get; init; } // How far, from 0 to 1.
    public (string Id, string Title)[] Games { get; init; } = [];
    public Achievement[] Earned { get; init; } = []; // Some of them: the latest, then what comes next.
}

// What is known about one game. Length is in minutes. All of it is read beside the screen. Place are rows that somebody else has worked out: folder, size, emulator, backups.
public sealed record ChapterFacts(string Id, string Title, string? Console, PlayTime? Played, PlaySpan[] Sessions, (int? Main, int? Everything) Length, GameText? Text, int? Age,
    (int Earned, int Total)? Achievements, (string Label, string Value)[] Place, (string Id, string Title)[] Alike)
{
    public GameUpdate? Update { get; init; }
    public Achievement[] List { get; init; } = [];
}

/// <summary>The chapters of a game. One about which nothing is known is not there: an empty page is no fun to look at.</summary>
public static class GameChapters
{
    private const int Months = 12, Latest = 4, Ahead = 2;
    private static readonly CultureInfo English = CultureInfo.InvariantCulture;

    public static GameChapter[] Of(ChapterFacts facts, DateTimeOffset now, TimeZoneInfo zone) =>
        [.. new[] { Time(facts, now, zone), Earned(facts), About(facts), News(facts), Here(facts), Similar(facts) }.OfType<GameChapter>()];

    private static GameChapter? Time(ChapterFacts facts, DateTimeOffset now, TimeZoneInfo zone)
    {
        var sessions = facts.Sessions.Where(one => one.Length > TimeSpan.Zero).OrderBy(one => one.Start).ToArray();
        var total = facts.Played?.Total ?? TimeSpan.Zero;
        var (main, everything) = facts.Length;
        if (total <= TimeSpan.Zero && sessions.Length == 0 && main == null && everything == null) return null;
        List<(string, string)> rows = [];
        if (sessions.Length > 0)
        {
            var longest = sessions.MaxBy(one => one.Length);
            rows.Add((Say.It("Sessions"), sessions.Length.ToString("N0", English)));
            rows.Add((Say.It("Longest"), $"{PlayTexts.Length(longest.Length)}, {Date(longest.Start, zone)}"));
            rows.Add((Say.It("First played in Sofaro"), Date(sessions[0].Start, zone)));
        }
        if (main is > 0) rows.Add((Say.It("The story takes"), Hours(main.Value)));
        if (everything is > 0 && everything != main) rows.Add((Say.It("Everything takes"), Hours(everything.Value)));
        // Only while it says something: who has played for longer than the story lasts plays for another reason.
        float? part = main is > 0 && total > TimeSpan.Zero && total.TotalMinutes < main.Value ? (float)(total.TotalMinutes / main.Value) : null;
        var under = total <= TimeSpan.Zero ? Say.It("You have not played it yet.")
            : part is { } far ? Say.It($"About {Math.Max(1, (int)Math.Round(far * 100))} % of the time the story takes.")
            : main is > 0 ? Say.It("Longer than the story takes.") : null;
        return new(ChapterKind.Time, Say.It("Your time"), total > TimeSpan.Zero ? PlayTexts.Length(total) : Say.It("Still ahead of you"), under, [.. rows]) { Bars = Bars(sessions, now, zone), Part = part };
    }

    // The last twelve months. With only one of them it would be a single bar, and that says nothing.
    private static (string, float)[] Bars(PlaySpan[] sessions, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(1 - Months);
        var months = new double[Months];
        foreach (var (day, time) in sessions.SelectMany(one => PlayStats.Slices(one, zone)))
            if ((day.Year - first.Year) * 12 + day.Month - first.Month is >= 0 and < Months and var at) months[at] += time.TotalSeconds;
        double most = months.Max();
        return months.Count(one => one > 0) < 2 ? [] : [.. months.Select((time, i) => (first.AddMonths(i).ToString("MMM", English), (float)(time / most)))];
    }

    private static GameChapter? Earned(ChapterFacts facts) => facts.Achievements is not { Total: > 0 } known ? null
        : new(ChapterKind.Achievements, Say.It("Achievements"), $"{known.Earned} / {known.Total}",
            known.Earned == 0 ? Say.It("The first one is waiting.") : known.Earned >= known.Total ? Say.It("All of them. Nothing is left to earn.") : Say.It($"{known.Total - known.Earned} are left."), [])
        { Part = Math.Clamp((float)known.Earned / known.Total, 0, 1), Earned = Some(facts.List) };

    // The latest ones, and what the player can go for next: what is nearly done first. One that is hidden stays a secret.
    private static Achievement[] Some(Achievement[] all)
    {
        Achievement[] latest = [.. all.Where(one => one.Unlocked).OrderByDescending(one => one.UnlockedAt ?? DateTimeOffset.MinValue).Take(Latest)];
        return [.. latest, .. all.Where(one => !one.Unlocked && !one.Hidden).OrderByDescending(one => one.Progress is { Goal: > 0 } bar ? bar.Value / bar.Goal : 0).Take(Math.Max(Ahead, Latest + Ahead - latest.Length))];
    }

    private static GameChapter? About(ChapterFacts facts)
    {
        List<(string, string)> rows = [];
        if (facts.Console != null) rows.Add((Say.It("Console"), Consoles.Shown(facts.Console)));
        if (AboutTexts.Date(facts.Text?.Released, true) is { } released) rows.Add((Say.It("Released"), released));
        if (facts.Text?.Genre is { Length: > 0 } genre) rows.Add((Say.It("Genre"), genre));
        if (facts.Age is { } age) rows.Add((Say.It("Age"), age <= 0 ? Say.It("For everybody") : Say.It($"From {age}")));
        // The console alone stands in the first view already.
        return facts.Text?.Description == null && rows.Count < 2 ? null : new(ChapterKind.About, Say.It("About the game"), null, facts.Text?.Description, [.. rows]);
    }

    // Only with something to read. That there is an update stands in the first view already.
    private static GameChapter? News(ChapterFacts facts) => facts.Update is not { Notes: { Length: > 0 } notes } update ? null
        : new(ChapterKind.Update, Say.It("What the update brings"), update.Latest, notes, []);

    private static GameChapter? Here(ChapterFacts facts) => facts.Place.Length == 0 ? null : new(ChapterKind.Here, Say.It("On this PC"), null, null, facts.Place);

    private static GameChapter? Similar(ChapterFacts facts) => facts.Alike.Length == 0 ? null
        : new(ChapterKind.Alike, Say.It("More like this"), null, Say.It("From your own games."), []) { Games = facts.Alike };

    private static string Date(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).ToString("d MMMM yyyy", English);
    private static string Hours(int minutes) => minutes < 60 ? $"{minutes} min" : $"{(minutes + 30) / 60} h";
}

/// <summary>Which games of the player are like this one: the same series first, then the same genres. Never one that has only its console in common.</summary>
public static class AlikeGames
{
    public const int Most = 8;
    private static readonly HashSet<string> Small = new(StringComparer.Ordinal) { "the", "a", "an", "of", "and", "in", "to", "super", "new", "disney", "disneys" };

    public static (string Id, string Title)[] Of(Game game, IEnumerable<Game> all)
    {
        var (own, genres) = (Words(game.Title ?? game.Id), Genres(game));
        return [.. all.Where(other => other.Id != game.Id && other.Title != null && !string.Equals(other.Title, game.Title, StringComparison.OrdinalIgnoreCase))
            .Select(other => (Game: other, Points: Points(other))).Where(one => one.Points >= 2)
            .OrderByDescending(one => one.Points).ThenByDescending(one => one.Game.Console == game.Console).ThenBy(one => one.Game.Title, StringComparer.OrdinalIgnoreCase)
            .DistinctBy(one => one.Game.Title, StringComparer.OrdinalIgnoreCase).Take(Most).Select(one => (one.Game.Id, one.Game.Title!))];

        int Points(Game other) => Series(own, Words(other.Title!)) + Genres(other).Count(genres.Contains);
    }

    // One word alone says little: "The Legend of Zelda" and "The Legend of Kage", "Dragon Quest" and "Dragon Ball". So it takes two, or a title that
    // has only one ("Metroid"). With one of two it needs a genre as well, for "Sonic Rush" and "Sonic Adventure".
    private static int Series(string[] one, string[] other) => one.Length == 0 || other.Length == 0 || one[0] != other[0] ? 0
        : one.Length == 1 || other.Length == 1 || one[1] == other[1] ? 10 : 1;

    // The first two words that say something, and none that is only a number.
    private static string[] Words(string title) => [.. title.ToLowerInvariant().Split([' ', ':', '-', '\'', '’', '.', ',', '!'], StringSplitOptions.RemoveEmptyEntries)
        .Where(word => word.Length > 2 && !Small.Contains(word) && !word.All(char.IsDigit)).Take(2)];

    private static HashSet<string> Genres(Game game) => [.. (game.Genre ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(one => one.ToLowerInvariant())];
}
