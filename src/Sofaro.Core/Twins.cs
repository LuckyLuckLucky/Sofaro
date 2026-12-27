namespace Sofaro.Core;

// Two entries of the library that could be one game. One is the entry that stays when they are joined.
public sealed record TwinPair(string One, string Other, string Title, string OneFrom, string OtherFrom, string OneAt, string OtherAt)
{
    public string OtherTitle { get; init; } = "";
}

/// <summary>PC games that stand in the library twice, by their names. Only a question: two games of one name exist, and joined by mistake they
/// would mix their hours. What the player has said about two games is never asked again.</summary>
/// <remarks>On one console the same name is mostly another country or the second disc, see LibraryQuestions. On two consoles it is often one game that
/// the player has twice, see Across.</remarks>
public static class Twins
{
    private static readonly string[] First = [LibrarySources.Steam, LibrarySources.Epic, LibrarySources.Gog, LibrarySources.Xbox];

    public static TwinPair[] Find(LibrarySnapshot library)
    {
        var resolve = library.Resolver();
        var places = library.Installations.Where(i => i.State != InstallState.Missing && !i.Hidden).ToLookup(i => resolve(i.GameId), StringComparer.Ordinal);
        List<TwinPair> found = [];
        foreach (var same in LibraryGames.Shown(library).Where(game => Consoles.Of(game) == Consoles.Pc && places[game.Id].Any()).GroupBy(game => NameKey.Of(game.Title ?? ""), StringComparer.Ordinal).Where(same => same.Key.Length > 0))
        {
            var games = same.OrderBy(game => Rank(places[game.Id])).ThenBy(game => game.Id, StringComparer.Ordinal).ToArray();
            // Every two of them: the first one can be another game, and the other two are still one.
            for (int i = 0; i < games.Length; i++)
                foreach (var other in games.Skip(i + 1))
                    if (!Separated(library, places[games[i].Id], places[other.Id]))
                        found.Add(new(games[i].Id, other.Id, games[i].Title!, From(places[games[i].Id]), From(places[other.Id]), At(places[games[i].Id]), At(places[other.Id])) { OtherTitle = other.Title! });
        }
        return [.. found.OrderBy(pair => pair.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(pair => pair.One, StringComparer.Ordinal).ThenBy(pair => pair.Other, StringComparer.Ordinal)];
    }

    // More years than this between them: a new game of the old name.
    private const int YearsApart = 3;

    // One name on different consoles, the PC counts as one. Year: when it came out, null when nobody knows. Every other one is asked about with the
    // first, so three versions are two questions. From and At are the consoles and the files.
    public static TwinPair[] Across(LibrarySnapshot library, Func<string, int?> year)
    {
        var resolve = library.Resolver();
        var places = library.Installations.Where(i => i.State != InstallState.Missing && !i.Hidden).ToLookup(i => resolve(i.GameId), StringComparer.Ordinal);
        List<TwinPair> found = [];
        foreach (var same in LibraryGames.Shown(library).Where(game => places[game.Id].Any()).GroupBy(game => NameKey.Of(game.Title ?? ""), StringComparer.Ordinal).Where(same => same.Key.Length > 0 && same.Skip(1).Any()))
        {
            // The PC first, then the order in which the consoles stand everywhere.
            var order = Consoles.Order([.. same.Select(Consoles.Of).Distinct(StringComparer.Ordinal)]);
            var one = same.OrderBy(game => Array.IndexOf(order, Consoles.Of(game))).ThenBy(game => game.Id, StringComparer.Ordinal).ToArray();
            for (int i = 1; i < one.Length; i++)
            {
                if (one[..i].FirstOrDefault(game => Consoles.Of(game) != Consoles.Of(one[i]) && !(year(game.Id) is { } a && year(one[i].Id) is { } b && Math.Abs(a - b) > YearsApart) && !Separated(library, places[game.Id], places[one[i].Id])) is not { } first) continue;
                found.Add(new(first.Id, one[i].Id, first.Title!, Consoles.Shown(Consoles.Of(first)), Consoles.Shown(Consoles.Of(one[i])), File(places[first.Id]), File(places[one[i].Id])) { OtherTitle = one[i].Title! });
            }
        }
        return [.. found.OrderBy(pair => pair.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(pair => pair.One, StringComparer.Ordinal).ThenBy(pair => pair.Other, StringComparer.Ordinal)];
    }

    private static string File(IEnumerable<StoredInstallation> all) => all.Select(i => i.Source == LibrarySources.Emulated ? i.SourceKey : i.Folder).FirstOrDefault(path => path.Length > 0) ?? "";

    // The entry of a launcher stays: it keeps its place when the folder changes.
    private static int Rank(IEnumerable<StoredInstallation> all) => all.Select(i => Array.IndexOf(First, i.Source)).Where(at => at >= 0).DefaultIfEmpty(First.Length).Min();

    private static bool Separated(LibrarySnapshot library, IEnumerable<StoredInstallation> one, IEnumerable<StoredInstallation> other)
    {
        if (library.Apart.Length == 0) return false;
        var (here, there) = (Names(one), Names(other));
        return library.Apart.Any(pair => here.Contains(pair.One) && there.Contains(pair.Other) || there.Contains(pair.One) && here.Contains(pair.Other));

        static HashSet<(string, string)> Names(IEnumerable<StoredInstallation> all) => [.. all.Select(i => ApartPair.Name(i.Source, i.SourceKey))];
    }

    private static string From(IEnumerable<StoredInstallation> all) => string.Join(", ", all.Select(i => i.Source switch
    {
        LibrarySources.Steam => "Steam", LibrarySources.Epic => "Epic", LibrarySources.Gog => "GOG", LibrarySources.Xbox => "Xbox", LibrarySources.Recomp => "Port", LibrarySources.File => "games.json", _ => "Folder"
    }).Distinct().Order(StringComparer.Ordinal));

    private static string At(IEnumerable<StoredInstallation> all) => all.Select(i => i.Folder).FirstOrDefault(folder => folder.Length > 0) ?? "";
}

/// <summary>The page "The same game twice?". Painted like the settings.</summary>
public sealed class TwinsMenu
{
    private readonly Settings settings;
    private readonly Action<TwinPair> join, differ;
    private TwinPair[] pairs, near, across; // Pairs is the one of the two that is on the screen.
    private int group, row;
    private bool sure; // The first press asks: the hours are counted together from then on.

    public SettingsView View { get; private set; }

    // Across: the same name on several consoles. The page begins where there is something to say.
    public TwinsMenu(Settings settings, TwinPair[] pairs, Action<TwinPair> join, Action<TwinPair> differ, TwinPair[]? across = null)
    {
        (this.settings, this.pairs, near, this.across, this.join, this.differ) = (settings, pairs, pairs, across ?? [], join, differ);
        if (near.Length == 0 && this.across.Length > 0) (group, this.pairs) = (1, this.across);
        View = Build();
    }

    // The library has changed. The selection stays with its pair, or at its place in the list.
    // True: another pair is selected now than the one the player saw.
    public bool Update(TwinPair[] nextNear, TwinPair[]? nextAcross = null)
    {
        bool other = !(group == 0 ? nextAcross ?? across : nextNear).SequenceEqual(group == 0 ? across : near);
        (near, across) = (nextNear, nextAcross ?? across);
        var next = group == 0 ? near : across;
        if (other) View = Build();
        if (next.SequenceEqual(pairs)) return false;
        var stood = pairs.Length == 0 ? null : pairs[row];
        int at = Array.IndexOf(next, stood);
        sure &= at >= 0;
        (pairs, row) = (next, at >= 0 ? at : Math.Clamp(row, 0, Math.Max(0, next.Length - 1)));
        View = Build();
        return at < 0;
    }

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, Math.Max(0, pairs.Length - 1));
        if (next == row) return;
        (row, sure) = (next, false);
        View = Build();
    }

    public void Section(int step)
    {
        int next = Math.Clamp(group + step, 0, 1);
        if (next == group) return;
        (group, row, sure, pairs) = (next, 0, false, next == 0 ? near : across);
        View = Build();
    }

    public void Accept()
    {
        if (pairs.Length == 0) return;
        if (sure) join(pairs[row]);
        sure = !sure;
        View = Build();
    }

    public void Differ()
    {
        if (pairs.Length == 0) return;
        sure = false;
        differ(pairs[row]);
        View = Build();
    }

    // False: the page closes.
    public bool Back()
    {
        if (!sure) return false;
        sure = false;
        View = Build();
        return true;
    }

    private SettingsLine Line(TwinPair pair, int at) => new(pair.Title, sure && at == row ? "Join now?" : $"{pair.OneFrom} and {pair.OtherFrom}",
        sure && at == row ? group == 1 ? Say.It("They become one entry, with the hours of both. At the start you choose the console. The options of the game can separate them again.") : "They become one entry, with the hours of both. The options of the game can separate them again."
            : $"One in {Where(pair.OneAt)}, the other one{(pair.OtherTitle == "" || pair.OtherTitle == pair.Title ? "" : $" is called {pair.OtherTitle} and lies")} in {Where(pair.OtherAt)}. Is it one game or two?");

    private static string Where(string folder) => folder == "" ? "a place nobody knows" : folder;

    private SettingsView Build() => new(group, pairs.Length == 0 ? [new("Nothing to ask", "", group == 1 ? Say.It("No game stands there for more than one console, or you have said that they are different ones.") : "Every PC game stands in the library once, or you have said that they are two.")] : [.. pairs.Select(Line)], row, settings, false,
        pairs.Length == 0 ? [(HintKey.Back, "Back"), (HintKey.Section, "Section")] : [(HintKey.Accept, sure ? "Yes, one game" : "One game"), (HintKey.Reset, "Two games"), (HintKey.Back, sure ? "No" : "Back"), (HintKey.Section, "Section")])
    { Heading = "The same game twice?", Back = "Settings", Groups = ["PC games", Say.It("Several consoles")] };
}
