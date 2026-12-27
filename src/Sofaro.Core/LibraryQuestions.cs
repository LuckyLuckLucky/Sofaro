namespace Sofaro.Core;

// Written into the answers of the player. Never rename one.
// Partial: a file is missing or still being copied, or it was never set up. FileName: the title is only the name of a file. Twice: another game of the same console has
// the same name. Unknown: no source knows anything about it.
public enum GameDoubt { Partial, FileName, Twice, Unknown }

// Other: the game it is mistaken for. Place and OtherPlace: the files, so the player can tell them apart.
public sealed record GameQuestion(string GameId, string Title, string Console, GameDoubt Doubt, string Place, string? Other = null, string OtherPlace = "");

/// <summary>Games that need somebody to look at them. Only questions: nothing is changed or hidden by itself, and "It is fine so" is never asked again.
/// PC games that stand there twice have a page of their own (Twins).</summary>
public static class LibraryQuestions
{
    // The option of a game in which the answers stand, for example "Unknown|Twice:n12".
    public const string Option = "FineAsItIs";
    private static readonly string[] Regions = ["usa", "europe", "japan", "world", "germany", "france", "spain", "italy", "korea", "asia", "australia", "brazil", "china", "taiwan", "netherlands", "sweden", "canada", "uk"];

    // Knows: whether anything is known about a game, by its id. Null while the search for that still runs: then nobody is asked about it.
    public static GameQuestion[] Find(LibrarySnapshot library, Func<string, bool>? knows)
    {
        var resolve = library.Resolver();
        var places = library.Installations.Where(i => i.State != InstallState.Missing && !i.Hidden).ToLookup(i => resolve(i.GameId), StringComparer.Ordinal);
        var fine = library.Options.Where(option => option.Name == Option).ToDictionary(option => option.GameId, option => option.Value.Split('|'), StringComparer.Ordinal);
        bool Fine(string id, string what) => fine.TryGetValue(id, out var said) && said.Contains(what);
        List<GameQuestion> found = [];
        HashSet<string> asked = new(StringComparer.Ordinal);
        void Add(GameQuestion question)
        {
            // One question for each game, the most urgent one.
            if (asked.Contains(question.GameId) || Fine(question.GameId, Said(question)) || question.Other is { } other && Fine(other, $"{question.Doubt}:{question.GameId}")) return;
            asked.Add(question.GameId);
            found.Add(question);
        }

        var shown = LibraryGames.Shown(library).OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(game => game.Id, StringComparer.Ordinal).ToArray();
        string Console(Game game) => Consoles.Shown(Consoles.Of(game));
        // They stand in no list yet, so nobody would know why one is missing. What a store still loads is seen in the store.
        foreach (var game in library.Games.Where(game => !game.Hidden && resolve(game.Id) == game.Id).OrderBy(game => game.Shown, StringComparer.CurrentCultureIgnoreCase).ThenBy(game => game.Id, StringComparer.Ordinal))
            if (places[game.Id].Any() && places[game.Id].All(i => i.State == InstallState.Partial && i.Source is LibrarySources.Local or LibrarySources.Recomp or LibrarySources.Emulated))
                Add(new(game.Id, game.Shown, Consoles.Shown(places[game.Id].First().Console ?? Consoles.Pc), GameDoubt.Partial, File(places[game.Id])));
        foreach (var game in shown)
            if (IsFileName(game.Title, places[game.Id]) && knows?.Invoke(game.Id) != true)
                Add(new(game.Id, game.Title!, Console(game), GameDoubt.FileName, File(places[game.Id])));
        foreach (var same in shown.Where(game => places[game.Id].Any(i => i.Source == LibrarySources.Emulated)).GroupBy(game => (Consoles.Of(game), NameKey.Of(game.Title ?? ""))).Where(same => same.Key.Item2.Length > 0))
        {
            var games = same.ToArray();
            for (int i = 1; i < games.Length; i++)
                if (games[..i].FirstOrDefault(one => Region(places[one.Id]) == Region(places[games[i].Id]) && !Fine(games[i].Id, $"{GameDoubt.Twice}:{one.Id}") && !Fine(one.Id, $"{GameDoubt.Twice}:{games[i].Id}")) is { } first)
                    Add(new(games[i].Id, games[i].Title!, Console(games[i]), GameDoubt.Twice, File(places[games[i].Id]), first.Id, File(places[first.Id])));
        }
        if (knows != null)
            foreach (var game in shown)
                if (!game.Offline && !knows(game.Id)) Add(new(game.Id, game.Title ?? game.Id, Console(game), GameDoubt.Unknown, File(places[game.Id])));
        return [.. found.OrderBy(one => one.Doubt)]; // Stays in the order of the names.
    }

    private static string Said(GameQuestion question) => question.Other == null ? $"{question.Doubt}" : $"{question.Doubt}:{question.Other}";

    // The player says that it is right as it is.
    public static LibraryChange Fine(LibrarySnapshot library, GameQuestion question)
    {
        var said = library.Options.FirstOrDefault(option => option.GameId == library.Resolver()(question.GameId) && option.Name == Option)?.Value.Split('|') ?? [];
        return LibraryEdits.Option(library, question.GameId, Option, string.Join('|', said.Append(Said(question)).Distinct()));
    }

    // "bbhcotw": one word in small letters that is the name of the file, as sets for arcade machines have.
    private static bool IsFileName(string? title, IEnumerable<StoredInstallation> all) => title is { Length: >= 4 } && title.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)) && title.Any(char.IsAsciiLetter) &&
        all.Any(i => i.Source == LibrarySources.Emulated && string.Equals(Path.GetFileNameWithoutExtension(i.SourceKey), title, StringComparison.OrdinalIgnoreCase));

    private static string File(IEnumerable<StoredInstallation> all) => all.Select(i => i.Source == LibrarySources.Emulated ? i.SourceKey : i.Folder).FirstOrDefault(path => path.Length > 0) ?? "";

    // The countries in the name of the file. Two of them are wanted, one for each.
    private static string Region(IEnumerable<StoredInstallation> all) => string.Join(',', Path.GetFileNameWithoutExtension(File(all)).ToLowerInvariant().Split('(', ')', '[', ']', ',', '-', '_', ' ').Where(Regions.Contains).Distinct().Order(StringComparer.Ordinal));
}

/// <summary>The page "Games with a question". Painted like the settings.</summary>
public sealed class QuestionsMenu
{
    private readonly Settings settings;
    private readonly Action<GameQuestion> open, fine;
    private GameQuestion[] all;
    private int row;

    public SettingsView View { get; private set; }

    public QuestionsMenu(Settings settings, GameQuestion[] all, Action<GameQuestion> open, Action<GameQuestion> fine)
    {
        (this.settings, this.all, this.open, this.fine) = (settings, all, open, fine);
        View = Build();
    }

    // The library has changed. True: another question is selected now than the one the player saw.
    public bool Update(GameQuestion[] next)
    {
        if (next.SequenceEqual(all)) return false;
        var stood = all.Length == 0 ? null : all[row];
        int at = Array.IndexOf(next, stood);
        (all, row) = (next, at >= 0 ? at : Math.Clamp(row, 0, Math.Max(0, next.Length - 1)));
        View = Build();
        return at < 0;
    }

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, Math.Max(0, all.Length - 1));
        if (next == row) return;
        row = next;
        View = Build();
    }

    // One that is not whole has no options yet.
    private bool Opens => all.Length > 0 && all[row].Doubt != GameDoubt.Partial;
    public void Accept() { if (Opens) open(all[row]); }
    public void Fine() { if (all.Length > 0) fine(all[row]); }

    private static SettingsLine Line(GameQuestion one)
    {
        var (value, help) = one.Doubt switch
        {
            GameDoubt.Partial => (Say.It("Not complete"), Say.It($"A part of it is missing in {one.Place}, it is still being copied, or it was never set up. It appears among your games when it is whole.")),
            GameDoubt.FileName => (Say.It("Only a file name"), Say.It($"Nobody knows the name of {one.Place}. You can type one in its options.")),
            GameDoubt.Twice => (Say.It("There twice"), Say.It($"One is {one.Place}, the other one {one.OtherPlace}. You can hide one of them in its options.")),
            _ => (Say.It("Nothing known"), Say.It($"No source knows a game of this name. The right name helps, and you can type it in its options. It is {one.Place}."))
        };
        return new(one.Title, value, $"{one.Console}. {help}", Opens: one.Doubt != GameDoubt.Partial);
    }

    private SettingsView Build() => new(0, all.Length == 0 ? [new(Say.It("Nothing to ask"), "", Say.It("Every game is whole and has its name."))] : [.. all.Select(Line)], row, settings, false,
        all.Length == 0 ? [(HintKey.Back, Say.It("Back"))] : [.. Opens ? [(HintKey.Accept, Say.It("Options of the game"))] : Array.Empty<(HintKey, string)>(), (HintKey.Reset, Say.It("It is fine so")), (HintKey.Back, Say.It("Back"))])
    { Heading = Say.It("Games with a question"), Back = "Settings", Groups = [Say.It("Your games")] };
}
