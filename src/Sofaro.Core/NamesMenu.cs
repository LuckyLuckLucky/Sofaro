using System.Globalization;

namespace Sofaro.Core;

// What the game lacks as long as nobody knows which one it is. Sure: it has a text, but perhaps that of another game.
public enum NameNeed { Text, Sure, None }

// One game in the list "Names to check". Without hits nothing came near, and the player can only type a name.
public sealed record NameEntry(ChoiceKey Key, string Title, string? Console, NameHit[] Hits, NameNeed Need, DateTimeOffset? Played = null, bool Told = false);

public static class NamesList
{
    // Everything that is open now, the most important first. Text and played are asked with the id of the game the player sees.
    public static NameEntry[] Open(LibrarySnapshot library, IEnumerable<NameFinding> findings, DateOnly today, Func<string, GameText?> text, Func<string, DateTimeOffset?> played)
    {
        var may = NameRules.MayAsk(library);
        var games = library.Games.ToDictionary(game => game.Id, StringComparer.Ordinal);
        var choices = library.Choices.ToDictionary(choice => choice.Key);
        var resolve = library.Resolver();
        var places = new LibraryPlaces(library);
        var consoles = NameRules.Places(library, places).OrderBy(place => place.State).ThenBy(place => place.Id, StringComparer.Ordinal)
            .Select(place => (Game: resolve(place.GameId), Console: places.Console(place))).Where(place => place.Console != null).DistinctBy(place => place.Game).ToDictionary(place => place.Game, place => place.Console, StringComparer.Ordinal);
        List<NameEntry> open = [];
        foreach (var finding in findings)
        {
            if (!may.Contains(finding.GameId)) continue;
            ChoiceKey key = new(finding.GameId, finding.Source);
            var title = games[finding.GameId].Shown;
            var state = NameRules.Decide(title, finding, choices.GetValueOrDefault(key), today);
            if (state.Stand is not (NameStand.Ask or NameStand.Nothing)) continue;
            var words = text(finding.GameId);
            open.Add(new(key, title, finding.Console ?? consoles.GetValueOrDefault(finding.GameId), state.Hits, words?.Description == null ? NameNeed.Text : words.Doubtful ? NameNeed.Sure : NameNeed.None, played(finding.GameId), finding.Told));
        }
        return [.. open.OrderBy(entry => entry.Need == NameNeed.None).ThenByDescending(entry => entry.Played ?? DateTimeOffset.MinValue).ThenBy(entry => entry.Need)
            .ThenBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(entry => entry.Key.GameId, StringComparer.Ordinal)];
    }

    // One game, whatever Sofaro thinks about it: with everything that was ever offered, so also a wrong hit can be corrected.
    // Null: it was never looked for in a list, for example because its console has none.
    public static NameEntry? Of(LibrarySnapshot library, NameFinding? finding) =>
        finding == null || library.Games.FirstOrDefault(game => game.Id == finding.GameId) is not { } game ? null
            : new(new(finding.GameId, finding.Source), game.Shown, finding.Console, Fits(finding, game.Shown) ? [.. NameRules.All(finding)] : [], NameNeed.None);

    // It was looked up under this title, or the title was taken from what was found.
    private static bool Fits(NameFinding finding, string title) => NameRules.SameTitle(finding.Title, title) || NameRules.All(finding).Any(hit => NameRules.SameTitle(hit.Name, title));

    // What the row "Database" in the options says, and the name there, when one is known.
    public static (string Value, string? Name) Says(NameEntry entry, NameFinding? finding, DatabaseChoice? choice, DateOnly today)
    {
        if (choice is { IsNone: true } && NameRules.SameTitle(choice.Asked, entry.Title)) return ("None", null);
        if (choice?.Title is { } chosen) return (chosen, chosen);
        if (finding != null && !Fits(finding, entry.Title)) return ("Not looked up yet", null);
        if (finding?.Sure is { } sure && NameRules.SameTitle(sure.Name, entry.Title)) return (sure.Name, sure.Name);
        return NameRules.Decide(entry.Title, finding, choice, today).Use is { } use && entry.Hits.FirstOrDefault(hit => hit.Id == use)?.Name is { } name ? (name, name) : ("Not found", null);
    }

    // In the details of a game without a description, in its place.
    public static string? Question(NameEntry? entry) => entry is { Hits: [var first, ..], Need: NameNeed.Text } ? $"No description yet. Is this \"{first.Name}\"?" : null;

    // The value of the row in the settings: how many games lack something. Null: there is no question, so there is no row.
    public static string? Row(NameEntry[] open) => !open.Any(entry => entry.Hits.Length > 0) ? null
        : open.Count(entry => entry.Hits.Length > 0 && entry.Need != NameNeed.None) is > 0 and var count ? count.ToString(CultureInfo.InvariantCulture) : "";
}

// One line on home after a search, once in a session and never twice for the same game. Keep one for the session.
public sealed class NamesNews
{
    private bool said;

    // Quiet: a game starts, runs or has just ended, or a trailer plays. Then it is looked at again later. Told has to be remembered.
    public (string Text, ChoiceKey[] Told)? Look(NameEntry[] open, bool quiet)
    {
        if (said || quiet) return null;
        ChoiceKey[] news = [.. open.Where(entry => !entry.Told && entry.Hits.Length > 0 && entry.Need != NameNeed.None).Select(entry => entry.Key)];
        if (news.Length == 0) return null;
        said = true;
        return ($"{news.Length.ToString("N0", CultureInfo.InvariantCulture)} {(news.Length == 1 ? "name" : "names")} to check. Settings, Library.", news);
    }
}

// The screen "Names to check", drawn by the settings screen. Every answer is saved at once. A row that is on the screen keeps its place
// and its suggestions until the screen is closed, whatever a search finds meanwhile: nothing may change under the player's finger.
public sealed class NamesMenu
{
    public const string None = "None of these", Other = "Type a name…";
    private const int AtOnce = 20;

    private sealed class Row(NameEntry entry)
    {
        internal NameEntry Entry = entry;
        internal int At; // The hits, then "None of these", then "Type a name…". Without hits only the last one.
        internal (bool Done, string? Id) Answer;
        internal bool Looks; // For what the player typed.
        internal string? Asked; // The title the answer was given for.
        internal bool Fresh; // Answered on this screen.
        internal string? Note; // Instead of the help, until something else is chosen in this row.
        internal int Last => Entry.Hits.Length == 0 ? 0 : Entry.Hits.Length + 1;
        internal bool Types => At == Last;
        internal NameHit? Hit => At < Entry.Hits.Length ? Entry.Hits[At] : null;
        internal bool ShowsAnswer => Answer.Done && !Types && Hit?.Id == Answer.Id;
    }

    private sealed class Group(string name)
    {
        internal readonly string Name = name;
        internal readonly List<Row> Rows = [];
        internal NameEntry[] Waiting = [];
        internal int At, Most = AtOnce;
        internal string Label => Waiting.Length == 0 ? Name : FormattableString.Invariant($"{Name} {Rows.Count} of {Rows.Count + Waiting.Length}");
    }

    private readonly Group[] groups = [new("Which game?"), new("Nothing found")];
    private readonly string from; // Where B leads.
    private Group group;
    private string? trouble;

    public SettingsView View { get; private set; }
    public string Trace => $"Names/{Array.IndexOf(groups, group)}/{group.At}" + (group.Rows.Count > 0 ? "/" + Value(group.Rows[group.At]) : "");

    // The question with the suggestions that are on the screen now, also those for a typed name, and what was taken. That is null for
    // "None of these". False: it could not be saved, and the question stays open.
    public Func<NameEntry, NameHit?, bool>? Answer { get; init; }
    // The answer that is taken back: the number of the game, or null for "None of these", and the title it was given for.
    public Func<ChoiceKey, string?, string, bool>? TakeBack { get; init; }

    // Sofaro may look up games on the internet, so an answer has a consequence soon.
    public bool Online { get; init; } = true;

    // Opens the keyboard with the name of the game. What was found comes with Typed.
    public Action<NameEntry>? Type { get; init; }

    // Present is the answer a game has already, when the screen was opened for this one game.
    public NamesMenu(NameEntry[] open, string from = "Settings", DatabaseChoice? present = null)
    {
        this.from = from;
        group = groups[0];
        if (present is { Entry: { } entry, Title: { } name })
            open = [.. open.Select(one => one.Key != present.Key || one.Hits.Any(hit => hit.Id == entry) ? one : one with { Hits = [new(entry, name), .. one.Hits] })];
        Take(open);
        foreach (var row in groups.SelectMany(one => one.Rows).Where(row => row.Entry.Key == present?.Key))
        {
            // "None of these" was not about a game that has come up since then, and not about another title.
            if (present!.IsNone && (!NameRules.SameTitle(present.Asked, row.Entry.Title) || row.Entry.Hits.Any(hit => !present.Refused.Contains(hit.Id)))) continue;
            (row.Answer, row.Asked) = ((true, present.Entry), present.Asked);
            row.At = present.IsNone ? row.Entry.Hits.Length : Array.FindIndex(row.Entry.Hits, hit => hit.Id == present.Entry);
        }
        if (group.Rows.Count == 0 && groups[1].Rows.Count > 0) group = groups[1];
        View = Build();
    }

    // A search found something, or the lists were read again.
    public void Update(NameEntry[] open)
    {
        Take(open);
        View = Build();
    }

    // Why the library cannot be saved now, in the words of the library. Null when all is well.
    public void Trouble(string? why)
    {
        if (why == trouble) return;
        trouble = why;
        View = Build();
    }

    private void Take(NameEntry[] open)
    {
        var here = groups.SelectMany(one => one.Rows).ToDictionary(row => row.Entry.Key);
        foreach (var entry in open)
            if (here.TryGetValue(entry.Key, out var row)) row.Entry = row.Entry with { Hits = [.. row.Entry.Hits.Select(hit => entry.Hits.FirstOrDefault(other => other.Id == hit.Id && other.Detailed) ?? hit)] };
        foreach (var one in groups)
        {
            one.Waiting = [.. open.Where(entry => !here.ContainsKey(entry.Key) && entry.Hits.Length > 0 == (one == groups[0]))];
            Fill(one);
        }
    }

    private static void Fill(Group one)
    {
        int more = Math.Clamp(one.Most - one.Rows.Count, 0, one.Waiting.Length);
        one.Rows.AddRange(one.Waiting[..more].Select(entry => new Row(entry)));
        one.Waiting = one.Waiting[more..];
    }

    // Buttons

    private Row? Selected => group.Rows.Count == 0 ? null : group.Rows[group.At];
    private Group[] Shown() => [.. groups.Where(one => one.Rows.Count > 0)];

    public void Section(int step)
    {
        var all = Shown();
        if (all.Length < 2) return;
        Select(all[Math.Clamp(Array.IndexOf(all, group) + step, 0, all.Length - 1)], null);
    }

    public void Move(int step)
    {
        if (Selected != null) Select(group, Math.Clamp(group.At + step, 0, group.Rows.Count - 1));
    }

    public void Change(int step)
    {
        if (Selected is not { } row) return;
        int next = Math.Clamp(row.At + step, 0, row.Last);
        if (next == row.At) return;
        row.At = next;
        if (!row.Looks) row.Note = null;
        View = Build();
    }

    public void Accept()
    {
        if (Selected is not { } row || row.ShowsAnswer) return;
        if (row.Types)
        {
            Type?.Invoke(row.Entry);
            return;
        }
        if (Answer?.Invoke(row.Entry, row.Hit) == false)
        {
            Unsaved(row);
            return;
        }
        (row.Answer, row.Asked, row.Fresh, row.Note) = ((true, row.Hit?.Id), row.Entry.Title, true, null);
        // The next open one, from here on and then from the top. When all have an answer, the next twenty come.
        int next = group.Rows.FindIndex(group.At, one => !one.Answer.Done);
        if (next < 0) next = group.Rows.FindIndex(one => !one.Answer.Done);
        if (next < 0 && group.Waiting.Length > 0)
        {
            next = group.Rows.Count;
            group.Most = next + AtOnce;
            Fill(group);
        }
        Select(group, next < 0 ? group.At : next);
    }

    public void Reset()
    {
        if (Selected is not { Answer.Done: true } row) return;
        if (TakeBack?.Invoke(row.Entry.Key, row.Answer.Id, row.Asked ?? row.Entry.Title) == false)
        {
            Unsaved(row);
            return;
        }
        (row.Answer, row.Note) = (default, null);
        View = Build();
    }

    private void Unsaved(Row row)
    {
        row.Note = "Answers cannot be saved now." + (trouble == null ? "" : " " + trouble);
        View = Build();
    }

    // Always closes the screen. What has no answer stays open.
    public bool Back() => false;

    private Row? Of(ChoiceKey key) => groups.SelectMany(one => one.Rows).FirstOrDefault(one => one.Entry.Key == key);

    // The player typed a name, and it is being looked for.
    public void Looking(ChoiceKey key)
    {
        if (Of(key) is not { } row) return;
        (row.Looks, row.Note) = (true, "Looking…");
        View = Build();
    }

    // What was found for the name the player typed, the best first. Null: there was no list to look in.
    public void Typed(ChoiceKey key, NameHit[]? hits)
    {
        if (Of(key) is not { } row) return;
        row.Looks = false;
        row.Note = hits == null ? "The list of games could not be loaded. Try again later." : hits.Length == 0 ? "Nothing by that name. Try fewer words." : null;
        if (hits is { Length: > 0 })
        {
            var old = row.Entry.Hits;
            // Year and maker that are known stay.
            hits = [.. hits.Select(hit => hit.Detailed ? hit : old.FirstOrDefault(one => one.Id == hit.Id && one.Detailed) ?? hit)];
            if (row.Types)
            {
                row.Entry = row.Entry with { Hits = [.. hits.Concat(old).DistinctBy(hit => hit.Id)] };
                row.At = 0;
            }
            else
            {
                // The player has gone on meanwhile. What is under the finger stays there, the new ones stand behind it.
                NameHit[] all = [.. old.Select(hit => hits.FirstOrDefault(one => one.Id == hit.Id) ?? hit), .. hits.ExceptBy(old.Select(hit => hit.Id), hit => hit.Id)];
                if (row.At >= old.Length) row.At = old.Length == 0 ? all.Length + 1 : row.At + all.Length - old.Length;
                row.Entry = row.Entry with { Hits = all };
            }
        }
        View = Build();
    }

    private void Select(Group next, int? at)
    {
        if (at is { } row) next.At = row;
        group = next;
        View = Build();
    }

    // Picture

    private static string Value(Row row) => row.Types ? Other : (row.Hit?.Name ?? None) + (row.ShowsAnswer ? " ✓" : row.Hit != null ? "?" : "");

    private SettingsView Build()
    {
        var all = Shown() is { Length: > 0 } some ? some : [group];
        var row = Selected;
        (HintKey, string)[] hints =
        [
            .. row is { Last: > 0 } ? [(HintKey.Change, "Change")] : Array.Empty<(HintKey, string)>(),
            .. row is { ShowsAnswer: false } ? [(HintKey.Accept, row.Types ? "Type" : "Take")] : Array.Empty<(HintKey, string)>(),
            (HintKey.Back, "Back"),
            .. row is { Answer.Done: true } ? [(HintKey.Reset, "Take back")] : Array.Empty<(HintKey, string)>(),
            .. all.Length > 1 ? [(HintKey.Section, "Section")] : Array.Empty<(HintKey, string)>()
        ];
        SettingsLine[] lines = row == null ? [new("No names to check", "", "Sofaro knows which games these are.")] : [.. group.Rows.Select(one =>
            new SettingsLine(one.Entry.Console == null ? one.Entry.Title : $"{one.Entry.Title} · {Consoles.Shown(one.Entry.Console)}", Value(one), Help(one), Less: one.At > 0, More: one.At < one.Last))];
        return new(Math.Max(0, Array.IndexOf(all, group)), lines, row == null ? 0 : group.At, new(), false, hints)
        {
            Heading = "Names to check", Back = from, Groups = [.. all.Select(one => one.Label)]
        };
    }

    private string Help(Row row)
    {
        if (row.Note != null) return row.Note;
        if (row.Answer.Done && row.Fresh && trouble != null) return trouble;
        if (row.ShowsAnswer && row.Answer.Id != null && row.Fresh && Online) return "Text, play length and videos follow with the next search.";
        if (row.Types && row.Answer is (true, null)) return "You answered \"None of these\". Type another name, or take that back.";
        if (row.Types) return "Another name for the search. The title of the game stays as it is.";
        if (row.Hit is not { } hit) return "Sofaro asks again only when a game comes nearer than these.";
        string?[] known = [hit.Year?.ToString(CultureInfo.InvariantCulture), hit.Maker];
        var facts = string.Join(" · ", known.Where(one => !string.IsNullOrWhiteSpace(one)));
        return (facts.Length == 0 ? "" : facts + ". ") + "Left and right show others.";
    }
}
