using System.Globalization;

namespace Sofaro.Core;

// What is known about the achievements of one game.
public sealed record GameEarned(string Game, string Title, string Console, GameAchievements All)
{
    public int Earned => All.UnlockedCount ?? 0;
    // Nothing is missing. Only for a game whose whole list is known.
    public bool Whole => All.Total is { } total && total > 0 && Earned >= total;
}

/// <summary>The page over the achievements of all games: which ones are nearly complete, what was earned last, and every game that has some.
/// Painted like the settings. A list that lies on the services and was never loaded is not here: this page asks nobody.</summary>
public sealed class AllAchievementsMenu
{
    private const int Near = 40, Newest = 100;
    private static readonly CultureInfo English = CultureInfo.InvariantCulture;
    private readonly Settings settings; // The screen of the settings paints this too.
    private readonly DateTimeOffset now;
    private readonly TimeZoneInfo zone;
    private (SettingsLine Line, string? Game)[][] rows = [[], [], []];
    private int group, row, looked, of;
    private bool moved, done;

    public SettingsView View { get; private set; }

    public AllAchievementsMenu(Settings settings, DateTimeOffset now, TimeZoneInfo zone)
    {
        (this.settings, this.now, this.zone) = (settings, now, zone);
        View = Build();
    }

    // The games that were looked at so far, and how many there are to look at. They come while the page is open.
    public void Take(IReadOnlyCollection<GameEarned> games, int looked, int of)
    {
        var stood = moved && Lines is { Length: > 0 } before && row < before.Length ? before[row] : default;
        (this.looked, this.of, done) = (looked, of, looked >= of);
        rows = [NearlyDone(games), Last(games), All(games)];
        // The selection stays on its row. In the list of what was earned a game has many.
        int at = stood.Line == null ? -1 : Array.FindIndex(Lines, one => one.Game == stood.Game && one.Line.Name == stood.Line.Name);
        row = at >= 0 ? at : Math.Clamp(row, 0, Math.Max(0, Lines.Length - 1));
        View = Build();
    }

    private (SettingsLine Line, string? Game)[] Lines => rows[group];

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, Math.Max(0, Lines.Length - 1));
        if (next == row) return;
        (row, moved) = (next, true);
        View = Build();
    }

    public void Section(int step)
    {
        int next = Math.Clamp(group + step, 0, rows.Length - 1);
        if (next == group) return;
        (group, row, moved) = (next, 0, false);
        View = Build();
    }

    // The game whose page A opens. Null: this row belongs to none.
    public string? Chosen => row < Lines.Length ? Lines[row].Game : null;

    // Only games that were begun, or this would be a list of everything that nobody has played.
    private static (SettingsLine, string?)[] NearlyDone(IEnumerable<GameEarned> games) => [.. games.Where(one => one is { Whole: false, Earned: > 0, All.Total: > 0 })
        .OrderByDescending(one => one.Earned / (double)one.All.Total!.Value).ThenBy(one => one.All.Total - one.Earned).ThenBy(one => one.Title, StringComparer.OrdinalIgnoreCase).Take(Near)
        .Select(one =>
        {
            int left = one.All.Total!.Value - one.Earned;
            // The one that is furthest, but never the name of a hidden one.
            var next = one.All.List.Where(goal => goal is { Unlocked: false, Hidden: false, Progress: { Goal: > 0 } }).MaxBy(goal => goal.Progress!.Value / goal.Progress.Goal);
            var help = (left == 1 ? Say.It("1 is left.") : Say.It($"{left} are left.")) + (next == null ? "" : " " + Say.It($"Nearest: {Line(next.Title)}, {Number(next.Progress!.Value)} of {Number(next.Progress.Goal)}."));
            return (new SettingsLine(Line(one.Title), Say.It($"{one.Earned} of {one.All.Total}"), help, Opens: true), (string?)one.Game);
        })];

    private (SettingsLine, string?)[] Last(IEnumerable<GameEarned> games) => [.. games.SelectMany(one => one.All.List.Where(goal => goal is { Unlocked: true, UnlockedAt: not null }).Select(goal => (Game: one, Goal: goal)))
        .OrderByDescending(one => one.Goal.UnlockedAt).Take(Newest)
        .Select(one => (new SettingsLine(Line(one.Goal.Title), Day(one.Goal.UnlockedAt!.Value), Line(one.Game.Title) + (one.Goal.Description.Length == 0 ? "" : ": " + Line(one.Goal.Description)), Opens: true), (string?)one.Game.Game))];

    private static (SettingsLine, string?)[] All(IReadOnlyCollection<GameEarned> games)
    {
        var some = games.Where(one => one.Earned > 0 || one.All.Total > 0).ToArray();
        if (some.Length == 0) return [];
        int whole = some.Count(one => one.Whole), earned = some.Sum(one => one.Earned), begun = some.Count(one => one.Earned > 0);
        var first = new SettingsLine(Say.It("Earned"), earned.ToString("N0", English), (begun == 1 ? Say.It("In 1 game.") : Say.It($"In {begun} games.")) + (whole == 0 ? "" : " " + (whole == 1 ? Say.It("1 is complete.") : Say.It($"{whole} are complete."))));
        return [(first, null), .. some.OrderByDescending(one => one.Whole).ThenByDescending(one => one.Earned).ThenBy(one => one.Title, StringComparer.OrdinalIgnoreCase)
            .Select(one => (new SettingsLine(Line(one.Title), one.Whole ? Say.It($"All {one.Earned}") : one.All.Total is { } total ? Say.It($"{one.Earned} of {total}") : Say.It($"{one.Earned} earned"),
                one.All.Problem ?? Consoles.Shown(one.Console), Opens: true), (string?)one.Game))];
    }

    private string Day(DateTimeOffset at) => PlayTexts.Day(at, now, zone) is { Length: > 0 } day ? char.ToUpperInvariant(day[0]) + day[1..] : "";
    private static string Number(double value) => value.ToString("0.##", English);
    // They come from the files of games and can hold anything.
    private static string Line(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private SettingsView Build()
    {
        var lines = Lines.Select(one => one.Line).ToArray();
        if (lines.Length == 0)
            lines = [!done ? new(Say.It("Looking…"), "", "") : group switch
            {
                0 => new(Say.It("Nothing begun"), "", Say.It("Games of which you have earned a part stand here, the nearly complete ones first.")),
                1 => new(Say.It("Nothing earned yet"), "", Say.It("What you earn stands here, the newest first.")),
                _ => new(Say.It("No achievements found"), "", Say.It("Sofaro reads them from the files of your games. With a key of your own, set under Library, also from Steam and RetroAchievements: open the page of a game once, then it stands here."))
            }];
        // How far it is, without a row of its own: every row would jump when it goes.
        var heading = done || of == 0 ? Say.It("Achievements") : Say.It($"Achievements, {looked} of {of} games");
        return new(group, lines, Math.Min(row, lines.Length - 1), settings, false,
            [.. Chosen == null ? [] : new[] { (HintKey.Accept, Say.It("Open the game")) }, (HintKey.Back, "Back"), (HintKey.Section, "Section")])
        { Heading = heading, Back = "Play time", Groups = [Say.It("Nearly complete"), Say.It("Earned last"), Say.It("All games")] };
    }
}
