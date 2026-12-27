using System.Globalization;

namespace Sofaro.Core;

// Everything known about the achievements of one game, from this PC and from the internet. Seen: when a service said it last.
// Uncertain: the service found the game by its title only. Problem: why there is nothing newer, in plain words.
public sealed record KnownAchievements(GameAchievements? All, DateTimeOffset? Seen = null, bool Uncertain = false, string? Problem = null)
{
    // The value of the row in the details. Null: there is no row. Trouble without anything kept has one, or nobody would learn that a
    // key is wrong.
    public string? Row => AchievementTexts.Row(All) ?? (All == null && Problem != null ? "Cannot be read right now" : null);
    // There is something behind the row: a list, or the reason why there is none.
    public bool Opens => Row != null && (All is { List.Length: > 0 } || (Problem ?? All?.Problem) != null);
}

public static class AchievementLists
{
    // Always one list for one game. The same list from two places is put together. Of two different ones, like that of a port and
    // that of the old game it was made from, the one of the place that starts counts.
    public static GameAchievements? One(GameAchievements? here, GameAchievements? online)
    {
        if (here == null || online == null) return here ?? online;
        if (here.Key != online.Key) return AchievementTexts.Row(here) == null ? online : here;
        // The service knows the real titles, a file sometimes only the ids.
        var (list, other) = online.WholeList ? (online, here) : (here, online);
        Dictionary<string, Achievement> rest = new(StringComparer.OrdinalIgnoreCase);
        foreach (var one in other.List) rest.TryAdd(one.Id, one);
        List<Achievement> all = [.. list.List.Select(one => rest.Remove(one.Id, out var twin) ? Both(one, twin) : one)];
        all.AddRange(rest.Values.Where(one => one.Unlocked || !list.WholeList));
        // A private profile takes nothing away from what lies here. A damaged file here does: its part of the count is not known.
        var state = here.Progress == ProgressState.Unreadable ? ProgressState.Unreadable : online.Progress == ProgressState.Unreadable ? here.Progress
            : here.Progress == ProgressState.Read || online.Progress == ProgressState.Read ? ProgressState.Read : ProgressState.None;
        string[] problems = [.. new[] { here.Problem, online.Problem }.OfType<string>().Distinct()];
        return new(here.Key, [.. all], list.WholeList, state, problems.Length == 0 ? null : string.Join(" ", problems));
    }

    // Earned in one place is earned, at the earlier time, and the bar that is further counts. The picture fits to that.
    private static Achievement Both(Achievement a, Achievement b)
    {
        bool unlocked = a.Unlocked || b.Unlocked;
        var at = a.UnlockedAt is { } first && b.UnlockedAt is { } second ? (first < second ? first : second) : a.UnlockedAt ?? b.UnlockedAt;
        return a with
        {
            Description = a.Description.Length > 0 ? a.Description : b.Description, Hidden = a.Hidden || b.Hidden, Unlocked = unlocked, UnlockedAt = at,
            Icon = (a.Unlocked == unlocked ? a.Icon : null) ?? (b.Unlocked == unlocked ? b.Icon : null) ?? a.Icon ?? b.Icon,
            Progress = a.Progress == null || b.Progress?.Value > a.Progress.Value ? b.Progress : a.Progress
        };
    }
}

// One line of the list. Covered: hidden, and its text is not shown. Of is what it stands for.
public sealed record AchievementRow(Achievement Of, string Title, string Text, string Value, bool Covered);

// Everything the list shows. A new object means something changed. Rows is the same object as long as only the selection moves.
public sealed record AchievementView(string Back, string Count, string[] Notes, string[] Groups, int Group, AchievementRow[] Rows, int Selected,
    (HintKey Key, string Label)[] Hints)
{
    public const string Heading = "Achievements", Empty = "There is no list to show right now.";
}

// The list of the achievements of one game: open ones first, then what was earned, the newest first.
public sealed class AchievementMenu
{
    private readonly string title;
    private readonly DateTimeOffset now;
    private readonly TimeZoneInfo zone;
    private readonly HashSet<string> uncovered = new(StringComparer.OrdinalIgnoreCase);
    private KnownAchievements known;
    private AchievementRow[] rows = [];
    private int open, selected; // Open is how many of the rows are not earned yet. They come first.
    private bool moved;

    public AchievementView View { get; private set; }

    public AchievementMenu(string title, KnownAchievements known, DateTimeOffset now, TimeZoneInfo zone)
    {
        (this.title, this.known, this.now, this.zone) = (title, known, now, zone);
        View = Take();
    }

    // No names of achievements: one of them can hold anything.
    public string Trace => rows.Length == 0 ? "achievements/none" : $"achievements/{selected + 1} of {rows.Length}/{(rows[selected].Covered ? "hidden" : selected < open ? "open" : "earned")}";

    // Something newer has arrived. The selection stays on its achievement, unless nobody has moved it yet.
    public void Update(KnownAchievements next)
    {
        if (ReferenceEquals(next, known)) return;
        var before = rows.Length == 0 || !moved ? null : rows[selected].Of.Id;
        known = next;
        View = Take(before);
    }

    public void Move(int step) => Select(selected + step);

    // To the first one of the other part.
    public void Section(int step)
    {
        if (open == 0 || open == rows.Length) return;
        int part = selected < open ? 0 : 1, next = Math.Clamp(part + step, 0, 1);
        if (next != part) Select(next == 0 ? 0 : open);
    }

    // Shows the text of a hidden one, and covers it again.
    public bool Accept()
    {
        if (rows.Length == 0 || !Hides(rows[selected].Of)) return false;
        var one = rows[selected].Of;
        if (!uncovered.Remove(one.Id)) uncovered.Add(one.Id);
        rows = [.. rows];
        rows[selected] = Row(one);
        View = Build();
        return true;
    }

    private void Select(int next)
    {
        next = Math.Clamp(next, 0, Math.Max(0, rows.Length - 1));
        if (next == selected) return;
        (selected, moved) = (next, true);
        View = Build();
    }

    private static bool Hides(Achievement one) => one is { Hidden: true, Unlocked: false };

    private AchievementView Take(string? select = null)
    {
        var all = known.All?.List ?? [];
        rows = [.. all.Where(one => !one.Unlocked).OrderBy(one => one.Hidden).Concat(all.Where(one => one.Unlocked).OrderByDescending(one => one.UnlockedAt ?? DateTimeOffset.MinValue)).Select(Row)];
        open = all.Count(one => !one.Unlocked);
        int at = select == null ? 0 : Array.FindIndex(rows, row => row.Of.Id.Equals(select, StringComparison.OrdinalIgnoreCase));
        selected = at >= 0 ? at : Math.Clamp(selected, 0, Math.Max(0, rows.Length - 1));
        return Build();
    }

    private AchievementRow Row(Achievement one)
    {
        static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        if (Hides(one) && !uncovered.Contains(one.Id)) return new(one, "Hidden", "", "", true);
        var value = one.Unlocked ? one.UnlockedAt is { } at ? Day(at) : "Earned"
            : one.Progress is { } bar ? $"{Number(bar.Value)} of {Number(bar.Goal)}" : "";
        return new(one, Line(one.Title), Hides(one) && one.Description.Length == 0 ? "There is no description of it." : Line(one.Description), value, false);
    }

    private static string Line(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private string Day(DateTimeOffset at) => PlayTexts.Day(at, now, zone) is var day ? char.ToUpperInvariant(day[0]) + day[1..] : "";

    private AchievementView Build()
    {
        List<string> notes = [.. new[] { known.All?.Problem, known.Problem }.OfType<string>().Distinct().Select(text => text.EndsWith('.') ? text : text + ".")];
        if (known.Uncertain) notes.Add("Found by the title only, so it may be another game of this name.");
        // What a service said a moment ago needs no day.
        if (known.Seen is { } seen && now - seen > TimeSpan.FromHours(1)) notes.Add($"Last updated {PlayTexts.Day(seen, now, zone)}.");
        bool both = open > 0 && open < rows.Length;
        (HintKey, string)[] hints =
        [
            .. rows.Length > 0 && Hides(rows[selected].Of) ? [(HintKey.Accept, rows[selected].Covered ? "Show" : "Hide")] : Array.Empty<(HintKey, string)>(),
            (HintKey.Back, "Back"),
            .. both ? [(HintKey.Section, "Open / earned")] : Array.Empty<(HintKey, string)>()
        ];
        string[] groups = rows.Length == 0 ? []
            // Nobody knows what is earned.
            : known.All?.Progress == ProgressState.Unreadable && open == rows.Length ? [$"All {open}"] : [.. open > 0 ? [$"Open {open}"] : Array.Empty<string>(), .. open < rows.Length ? [$"Earned {rows.Length - open}"] : Array.Empty<string>()];
        return new(title, known.Row ?? "", [.. notes], groups, both && selected >= open ? 1 : 0, rows, selected, hints);
    }
}
