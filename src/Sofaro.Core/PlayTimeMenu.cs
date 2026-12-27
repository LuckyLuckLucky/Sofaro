using System.Globalization;

namespace Sofaro.Core;

/// <summary>The screen "Play time": what was played this week, month, year and in all. Painted like the settings.</summary>
public sealed class PlayTimeMenu
{
    private static readonly string[] Groups = ["This week", "This month", "This year", "All"];
    private static readonly CultureInfo English = CultureInfo.InvariantCulture;
    private readonly Settings settings; // The screen of the settings paints this too.
    private PlayPeriod[]? periods;
    private bool failed;
    private Func<string, string> title = id => id;
    private int group, row;

    public SettingsView View { get; private set; }

    // The hours of the launcher from before are on this PC and were never taken over. The last row says so and leads there.
    public bool Before
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            row = Math.Min(row, Rows().Length - 1);
            View = Build();
        }
    }
    public bool OnBefore => Before && (periods != null || failed) && row == Rows().Length - 1;

    public PlayTimeMenu(Settings settings)
    {
        this.settings = settings;
        View = Build();
    }

    // One for each group, worked out beside the screen. Title gives the name of a game, also of one that is no longer listed.
    public void Take(PlayPeriod[] all, Func<string, string> names)
    {
        (periods, title) = (all, names);
        row = Math.Min(row, Rows().Length - 1);
        View = Build();
    }

    // The log could not be read.
    public void Fail()
    {
        failed = true;
        View = Build();
    }

    public void Move(int step) => Select(group, Math.Clamp(row + step, 0, View.Lines.Length - 1));

    public void Section(int step) => Select(Math.Clamp(group + step, 0, Groups.Length - 1), 0);

    private void Select(int inside, int at)
    {
        if ((inside, at) == (group, row)) return;
        if (inside != group) at = 0;
        (group, row) = (inside, at);
        View = Build();
    }

    private SettingsLine[] Rows() => Before && (periods != null || failed)
        ? [.. Lines(), new(Say.It("Play time from Playnite"), Say.It("Not taken over yet"), Say.It("Your hours in Playnite and Lumen are on this PC, but they do not count here yet. Sofaro shows what it would take over and asks before."), Opens: true)] : Lines();

    private SettingsLine[] Lines()
    {
        if (failed) return [new("Could not be read", "", "Another program may hold the log of your sessions. Open this screen again in a moment.")];
        if (periods == null) return [new("Adding it up…", "", "")];
        var now = periods[group];
        if (now.Total <= TimeSpan.Zero) return [new(now.Range == PlayRange.All ? "Nothing played yet" : "Nothing played", "", "Your games and hours stand here after you have played.")];
        var span = now.Bars.Length > 0 ? Ends(now) : "";
        List<SettingsLine> lines = [new("Played", (now.About ? "About " : "") + PlayTexts.Length(now.Total), $"{Count(now.Games, "game")} on {Count(now.Days, "day")}{span}.")];
        // Hours from before Sofaro have games, but no days.
        if (now.Days == 0 || now.Undated > TimeSpan.Zero) lines[0] = lines[0] with { Help = $"{Count(now.Games, "game")}." };
        if (now.Longest is { } longest) lines.Add(new("Longest session", PlayTexts.Length(longest.Length), $"{title(longest.Game)}, {longest.Start.ToLocalTime().ToString("d MMMM yyyy", English)}."));
        int place = 0;
        foreach (var (game, time) in now.Most) lines.Add(new($"{++place}.  {title(game)}", PlayTexts.Length(time), $"{Math.Max(1, (int)Math.Round(100 * time.TotalHours / now.Total.TotalHours))} % of this time."));
        if (now.Undated > TimeSpan.Zero) lines.Add(new("Without a day", PlayTexts.Length(now.Undated), "From before Sofaro. Nobody wrote down when that was, so these hours count only here and stand in no bar."));
        return [.. lines];
    }

    private static string Ends(PlayPeriod now) => now.Range switch
    {
        PlayRange.Week => $" since Monday, {now.From.ToString("d MMMM", English)}",
        PlayRange.All when now.Days > 0 => $" since {now.From.ToString("MMMM yyyy", English)}",
        _ => ""
    };

    private static string Count(int number, string what) => number == 1 ? $"1 {what}" : $"{number.ToString("N0", English)} {what}s";

    private SettingsView Build()
    {
        var bars = periods?[group] is { Days: > 0 } now ? Bars(now) : null;
        return new(group, [.. Rows().Select(line => bars == null ? line : line with { Preview = SettingsPreview.Bars })], row, settings, false, [(HintKey.Accept, OnBefore ? Say.It("Take it over") : Say.It("All achievements")), (HintKey.Back, "Back"), (HintKey.Section, "Section")])
        { Heading = "Play time", Groups = Groups, Bars = bars };
    }

    // A label only where there is room for one.
    private static (string Label, float Part)[] Bars(PlayPeriod now)
    {
        double most = Math.Max(1, now.Bars.Max(bar => bar.Time.Ticks));
        return [.. now.Bars.Select((bar, i) => (now.Range switch
        {
            PlayRange.Week => bar.From.ToString("ddd", English),
            PlayRange.Month => i == 0 || (i + 1) % 5 == 0 && i + 1 < 31 ? $"{i + 1}" : "",
            PlayRange.Year => bar.From.ToString("MMM", English),
            _ => $"{bar.From.Year}"
        }, (float)(bar.Time.Ticks / most)))];
    }
}
