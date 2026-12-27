using System.Globalization;
using Sofaro.Core;

namespace Sofaro.Application;

// Yes, No or nothing. A question without an answer stays open and is asked again next time.
public sealed record PriorAnswers(IReadOnlySet<PriorPair> Yes, IReadOnlySet<PriorPair> No)
{
    public static readonly PriorAnswers None = new(new HashSet<PriorPair>(), new HashSet<PriorPair>());
}

public enum LumenStage { Reading, Failed, Ready, Working, Done }

// What the screen knows from its worker. Searching: Sofaro still looks for games, so existing ones would look missing.
public sealed record LumenState(LumenStage Stage, PriorPlan? Plan = null, string? Problem = null, string? Report = null, bool Searching = false, int Covers = 0, int? Copied = null);

// "Import from Lumen": the preview, the questions only the player can answer, and the result. It uses the settings screen.
public sealed class LumenMenu
{
    private enum Group { Overview, Same, Names }
    private enum Answer { Yes, No, Later }
    private const string None = "Nothing new to take over.";

    private readonly Dictionary<PriorPair, Answer> answers = [];
    private readonly HashSet<PriorPair> names = [];
    private bool moved; // The selection jumped to the import by itself. The next press was meant for something else.
    private Group group;
    private int row;

    public LumenState State { get; private set; } = new(LumenStage.Reading);
    public SettingsView View { get; private set; }

    // Start is called with the answers and the chosen names. Read looks at Playnite's library again.
    public Action<PriorAnswers, IReadOnlySet<PriorPair>>? Start { get; init; }
    public Action? Read { get; init; }

    public LumenMenu() => View = Build();

    public void Update(LumenState next)
    {
        // While Playnite is read again, the screen stays as it is. Only the buttons rest.
        if (next is { Stage: LumenStage.Reading, Plan: null } && State.Plan != null && State.Stage is LumenStage.Ready or LumenStage.Reading)
            next = State with { Stage = LumenStage.Reading };
        if (next == State) return;
        // The selection belongs to an entry, not to a row: after a new preview other rows can stand there.
        var (before, kept) = (group, Selected);
        if (next.Stage == LumenStage.Done && State.Stage != LumenStage.Done) (group, row) = (Group.Overview, 0);
        State = next;
        if (kept != null && Groups().Contains(group) && Array.FindIndex(Lines(group), line => Pair(line) == kept) is >= 0 and var at) row = at + (group == Group.Names ? 1 : 0);
        else if (kept != null || !Groups().Contains(group)) (group, row) = (Group.Overview, 0);
        row = Math.Min(row, Count - 1);
        moved |= before != Group.Overview && group == Group.Overview && next.Stage != LumenStage.Done;
        View = Build();
    }

    // How many questions are open, for the row in the settings.
    public static int Open(PriorPlan? plan) => plan?.Lines.Count(line => line.Question != null) ?? 0;

    // What waits for its game, for the row in the settings. A search alone never takes it over. Null when nothing waits.
    public static string? Waits(PriorPlan? plan)
    {
        var waiting = plan?.Lines.Where(line => line is { GameId: null, Question: null, Match: PriorMatch.None, Counted: false } && line.Game.Holds).ToArray() ?? [];
        long seconds = waiting.Sum(line => line.Game.Seconds);
        bool one = waiting.Length == 1;
        return waiting.Length == 0 ? null
            : $"{Number(waiting.Length, "game")}{(seconds > 0 ? $" with {Hours(seconds)}" : "")} {(one ? "is" : "are")} waiting. When {(one ? "it is" : "they are")} in Sofaro, import again.";
    }

    // For screen.csv: only places and answers. Titles and folders are personal.
    public string Trace => $"Import/{State.Stage}/{group}/{row}" + (group == Group.Same ? $"/{Of(Questions[row])}" : "");

    private PriorLine[] Questions => State.Plan?.Lines.Where(line => line.Question != null).ToArray() ?? [];
    // By the names that stand on the left, which are Sofaro's.
    // A game that is still asked about has a name to choose only after a yes.
    private PriorLine[] Titles => State.Plan?.Lines.Where(line => line.Title == PriorTitle.Ask && (line.Question == null || Of(line) == Answer.Yes))
        .OrderBy(Ours, StringComparer.CurrentCultureIgnoreCase).ToArray() ?? [];
    private static string Ours(PriorLine line) => line.Current ?? line.Question!.Title;
    private PriorLine[] Lines(Group of) => of switch { Group.Same => Questions, Group.Names => Titles, _ => [] };
    private static PriorPair Pair(PriorLine line) => new(line.Game.Id, line.Question?.GameId ?? line.GameId!);
    // Null in the overview and on "All names".
    private PriorPair? Selected => Lines(group) is var lines && (group == Group.Names ? row - 1 : row) is >= 0 and var at && at < lines.Length ? Pair(lines[at]) : null;
    private Answer Of(PriorLine line) => answers.GetValueOrDefault(Pair(line), line.Question!.Likely ? Answer.Yes : Answer.Later);

    private Group[] Groups() => State.Plan != null && State.Stage is LumenStage.Ready or LumenStage.Working or LumenStage.Reading && Questions.Length + Titles.Length > 0
        ? [Group.Overview, .. Questions.Length > 0 ? [Group.Same] : Array.Empty<Group>(), .. Titles.Length > 0 ? [Group.Names] : Array.Empty<Group>()]
        : [Group.Overview];

    private int Count => group switch { Group.Same => Questions.Length, Group.Names => Titles.Length + 1, _ => Overview().Length };
    private bool Busy => State.Stage is LumenStage.Working or LumenStage.Reading;

    // Buttons

    public void Section(int step)
    {
        var all = Groups();
        int next = Math.Clamp(Array.IndexOf(all, group) + step, 0, all.Length - 1);
        if (Busy || all[next] == group) return;
        moved = false;
        (group, row) = (all[next], 0);
        View = Build();
    }

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, Count - 1);
        if (Busy || next == row) return;
        moved = false;
        row = next;
        View = Build();
    }

    public void Change(int step)
    {
        if (Busy) return;
        if (group == Group.Same)
        {
            var line = Questions[row];
            Set(line, (Answer)Math.Clamp((int)Of(line) + step, 0, 2));
        }
        else if (group == Group.Names) Take(step > 0);
    }

    // The next answer, and the first one after the last. In the overview only the first row does something.
    public void Accept()
    {
        if (Busy) return;
        if (group == Group.Same) Set(Questions[row], (Answer)(((int)Of(Questions[row]) + 1) % 3));
        else if (group == Group.Names) Take(row == 0 ? Titles.Any(line => !names.Contains(Pair(line))) : !names.Contains(Pair(Titles[row - 1])));
        else if (row != 0) return;
        else if (moved)
        {
            moved = false;
            View = Build();
        }
        else if (State.Stage == LumenStage.Failed) Read?.Invoke();
        else if (CanStart)
        {
            var open = Questions.ToLookup(Of, Pair);
            var chosen = Titles.Select(Pair).Where(names.Contains).ToHashSet();
            // Before the caller answers, so a second press finds a busy screen.
            Update(State with { Stage = LumenStage.Working });
            Start?.Invoke(new(open[Answer.Yes].ToHashSet(), open[Answer.No].ToHashSet()), chosen);
        }
    }

    public void Reset()
    {
        if (Busy) return;
        if (group == Group.Same && answers.Remove(Pair(Questions[row]))) View = Build();
        else if (group == Group.Names) Take(false);
    }

    // False: the screen closes. Never while something is being saved.
    public bool Back() => State.Stage == LumenStage.Working;

    private bool CanStart => State is { Stage: LumenStage.Ready, Searching: false, Plan: { } plan } && (!plan.IsEmpty || Questions.Length + Titles.Length > 0);

    private void Set(PriorLine line, Answer answer)
    {
        if (answer == Of(line)) return;
        answers[Pair(line)] = answer;
        View = Build();
    }

    private void Take(bool theirs)
    {
        bool changed = false;
        foreach (var line in row == 0 ? Titles : [Titles[row - 1]])
            changed |= theirs ? names.Add(Pair(line)) : names.Remove(Pair(line));
        if (changed) View = Build();
    }

    // Picture

    private SettingsView Build()
    {
        var all = Groups();
        var lines = group switch { Group.Same => [.. Questions.Select(Question)], Group.Names => Names(), _ => Overview() };
        (HintKey, string)[] hints = Busy ? [] :
        [
            .. group != Group.Overview ? [(HintKey.Change, "Change")]
                : row != 0 ? Array.Empty<(HintKey, string)>()
                : State.Stage == LumenStage.Failed ? [(HintKey.Accept, "Try again")]
                : CanStart ? [(HintKey.Accept, "Import")] : [],
            (HintKey.Back, "Back"),
            .. group != Group.Overview ? [(HintKey.Reset, "Reset")] : Array.Empty<(HintKey, string)>(),
            .. all.Length > 1 ? [(HintKey.Section, "Section")] : Array.Empty<(HintKey, string)>()
        ];
        return new(Array.IndexOf(all, group), lines, row, new(), false, hints)
        {
            Heading = "Import from Lumen", Back = "Settings",
            Groups = [.. all.Select(g => g switch { Group.Same => "Same game?", Group.Names => "Names", _ => "Overview" })]
        };
    }

    private SettingsLine[] Overview()
    {
        if (State is { Stage: LumenStage.Reading, Plan: null }) return [new("Import now", "Looking…", "Sofaro reads what Lumen and Playnite know about your games.")];
        if (State.Plan is not { } plan) return [new("Import now", "", State.Problem ?? "Playnite's library was not found.", Opens: true)];
        bool done = State.Stage == LumenStage.Done;
        // A yes that is not taken over yet counts in the preview as well.
        var yes = done ? [] : Questions.Where(line => Of(line) == Answer.Yes).ToArray();
        var matched = plan.Lines.Where(line => line.GameId != null).ToArray();
        // A game has either more or less time afterwards.
        var fewer = plan.Less.Select(row => row.GameId).ToHashSet(StringComparer.Ordinal);
        var timed = matched.Where(line => line.Seconds > 0 && !fewer.Contains(line.GameId!)).ToArray();
        long seconds = timed.Sum(line => line.Seconds) + yes.Sum(line => line.Game.Seconds);
        var lists = plan.Rows.Lists;
        int hides = matched.Where(line => line.Hides).DistinctBy(line => line.GameId).Count();
        // One that fits several games has its own line below.
        var waiting = plan.Lines.Where(line => line.GameId == null && line.Match != PriorMatch.Several && line.Game.Holds && !line.Counted && !yes.Contains(line)).ToArray();
        int several = plan.Lines.Count(line => line.Match == PriorMatch.Several && !line.Counted);

        List<SettingsLine> rows =
        [
            done ? new("Done", Number(matched.Length, "game"), State.Report == null ? "Everything is in Sofaro now." : $"The report is in {Middle(State.Report)}")
                : State.Stage == LumenStage.Working ? new("Import now", "Importing…", "Sofaro saves its safety copy and then your data.")
                : State.Stage == LumenStage.Reading ? new("Import now", "Looking…", "Sofaro reads what Lumen and Playnite know about your games.")
                : State.Searching ? new("Import now", "", "Looking for your games first…")
                : !CanStart ? new("Import now", "", None)
                : new("Import now", Number(matched.Length + yes.Length, "game"),
                    moved ? "The questions have changed, because more games were found. Look at them, or press again to import." : State.Problem ?? "Lumen and Playnite stay as they are. Sofaro makes a safety copy of its own library first.", Opens: true)
        ];
        if (seconds > 0) rows.Add(new("Play time", $"{Hours(seconds)}, {Number(timed.Length + yes.Count(line => line.Game.Seconds > 0), "game")}", "Is added to what you play in Sofaro." + (plan.Twice > 0 ? " " + PriorTwice.Text(plan.Twice) : "")));
        if (plan.Less.Length > 0) rows.Add(new("Less play time", $"{Hours(plan.Less.Sum(row => row.Seconds))}, {Number(plan.Less.Length, "game")}", "Playnite has less time for them now, or counts it for another game."));
        if (State.Covers > 0)
            rows.Add(new("Covers", done && State.Copied is { } copied ? $"{copied.ToString("N0", CultureInfo.InvariantCulture)} of {Number(State.Covers, "game")}" : Number(State.Covers, "game"), done ? "They are copied now, whenever no game runs. Playnite's pictures stay where they are." : "Sofaro copies the covers you have in Playnite. Its pictures stay where they are."));
        if (lists.Length > 0)
            rows.Add(new("Lists", Number(lists.Select(entry => entry.GameId).Distinct().Count(), "game"),
                $"{string.Join(", ", lists.Select(entry => entry.List).Distinct().Order(StringComparer.CurrentCultureIgnoreCase))}. Sofaro keeps them. It does not show lists yet."));
        if (hides > 0) rows.Add(new("Hidden games", hides.ToString(CultureInfo.InvariantCulture), "They stay hidden in Sofaro. You find them in the settings, under Library."));
        if (plan.NewSettings.Length > 0) rows.Add(new("Settings", plan.NewSettings.Length.ToString(CultureInfo.InvariantCulture), string.Join(", ", plan.NewSettings) + "."));
        if (waiting.Length > 0)
            rows.Add(new("Waiting", $"{Hours(waiting.Sum(line => line.Game.Seconds))}, {Number(waiting.Length, "game")}",
                "These games are not on this PC, or you have not decided yet. When one comes, its play time comes by itself."));
        string[] reasons = [.. several > 0 ? [$"{Number(several, "entry", "entries")} could belong to more than one game."] : Array.Empty<string>(), .. plan.Notes];
        if (reasons.Length > 0) rows.Add(new("Not taken over", reasons.Length == 1 ? "1 note" : $"{reasons.Length} notes", string.Join(" ", reasons)));
        return [.. rows];
    }

    private SettingsLine Question(PriorLine line)
    {
        var answer = Of(line);
        var (old, now) = (line.Game, line.Question!);
        var was = old.Folder ?? (old.Files.Length > 0 ? old.Files[0] : null);
        var last = old.LastPlayed is { } at ? $", last played {at.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}" : "";
        return new(now.Title, answer.ToString(), $"{Hours(old.Seconds)}{last}. {(was == null ? "" : $"It was in {Middle(was)} and ")}is now in {Middle(now.Folder)}.",
            Less: answer != Answer.Yes, More: answer != Answer.Later);
    }

    private SettingsLine[] Names()
    {
        var titles = Titles;
        int theirs = titles.Count(line => names.Contains(Pair(line)));
        return
        [
            new("All names", theirs == 0 ? "Keep Sofaro's" : theirs == titles.Length ? "Take Lumen's" : "Mixed", $"{Number(titles.Length, "game")} {(titles.Length == 1 ? "has" : "have")} another name in Lumen.",
                Less: theirs > 0, More: theirs < titles.Length),
            .. titles.Select(line => names.Contains(Pair(line))
                ? new SettingsLine(Ours(line), line.Game.Title, $"In Sofaro: {Ours(line)}. In Lumen: {line.Game.Title}.", Less: true)
                : new SettingsLine(Ours(line), "Keep", $"In Sofaro: {Ours(line)}. In Lumen: {line.Game.Title}.", More: true))
        ];
    }

    private static string Number(int number, string one, string? many = null) =>
        $"{number.ToString("N0", CultureInfo.InvariantCulture)} {(number == 1 ? one : many ?? one + "s")}";

    private static string Hours(long seconds) => seconds >= 3600 ? $"{(seconds / 3600).ToString("N0", CultureInfo.InvariantCulture)} h"
        : seconds >= 60 ? $"{seconds / 60} min" : seconds > 0 ? "Under 1 min" : "No play time";

    // The end of a folder says more than its middle.
    private static string Middle(string path) => path.Length <= 60 ? path : path[..18] + "…" + path[^41..];
}
