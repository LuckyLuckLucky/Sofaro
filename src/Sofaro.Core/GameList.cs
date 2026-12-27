using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sofaro.Core;

// Games in the order of the list, with their search keys. Sorting thousands of titles takes longer than a picture,
// so an import makes this on its worker.
// Plain are the keys without signs and spaces: nobody types the hyphen of "Spider-Man" on a sofa.
// Consoles in the order of the player, only those with games.
public sealed record GameTable(Game[] Games, string[] Keys, string[] Plain, string[] Consoles)
{
    public static GameTable Of(Game[] games)
    {
        var comparer = StringComparer.Create(CultureInfo.InvariantCulture,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.NumericOrdering);
        Game[] sorted = [.. games];
        Array.Sort(sorted, (a, b) =>
        {
            int order = comparer.Compare(a.Title ?? a.Id, b.Title ?? b.Id);
            return order != 0 ? order : string.CompareOrdinal(a.Id, b.Id);
        });
        string[] keys = [.. sorted.Select(g => GameList.Fold(g.Title ?? g.Id))];
        return new(sorted, keys, [.. keys.Select(GameList.Plain)],
            Core.Consoles.Order(sorted.Select(Core.Consoles.Of)));
    }

    // Made with the table on its worker. Without them a list works them out itself.
    public GameLists? Lists { get; init; }
}

// Where the player is, for the two lines above the row: every console and the lists of the chosen one, with their games.
// Both have at least one row, also without any game. A new object means something changed.
public sealed record GamePlace((string Name, int Count)[] Consoles, int Console, (string Name, int Count)[] Lists, int List)
{
    // The keys of the lists. A list of the player can have the name of one of ours.
    public string[] Keys { get; init; } = [];

    // The kinds of games of the chosen console, and the chosen one. -1: none.
    public (string Name, int Count)[] Genres { get; init; } = [];
    public int Genre { get; init; } = -1;

    // The list a search looks through.
    public string Among { get; init; } = "";
}

// One row of games: a list, of all consoles or of one, or what a search found in it.
// Scroll is the first visible row. A changed library can move or remove the saved game.
public sealed class GameList
{
    private const string AllConsoles = "all"; // In selection.json, for none.
    private const int FarStep = 10;
    private Game[] games = [];
    private readonly string path;
    private readonly int rows;
    private string[] keys = [], plains = [];
    private Selection? before; // Of the search. It comes back when the search is cleared.
    private int[] all = [], positions = []; // The games of the list, and those of them that fit the search.
    private int index, top;
    private GameLists lists = null!;
    private string wanted = GameLists.All; // What the player chose. Where it is empty all games are shown, and it comes back with the first console that has it.
    private bool late; // The list of the last time is not filled yet. It may still come by itself, but not under a player who has gone on.
    private readonly Dictionary<(string? Console, string List), string> stood = []; // The game that was selected there.
    private GamePlace? place;
    private Func<(IReadOnlyDictionary<string, Played> Hours, DateTimeOffset Now, TimeZoneInfo Zone)>? hours;
    public string List { get; private set; } = GameLists.All;
    public string? ConsoleFilter { get; private set; }
    public string Query { get; private set; } = "";
    public string[] Consoles { get; private set; } = [];

    // The list of games.json, for the first start and for tests.
    public GameList(string folder, int visibleRows) : this(GameTable.Of(Read(folder)), folder, visibleRows) { }

    // The selection comes from the last time. An empty list is allowed: the games may still be searched for.
    // Resolve gives the id a game has now, as for Replace: Sofaro can have ended before the new one was written.
    public GameList(GameTable games, string folder, int visibleRows, Func<string, string>? resolve = null)
    {
        rows = visibleRows;
        path = Path.Combine(folder, "selection.json");
        Fill(games);
        Choose(wanted);
        Narrow();
        if (!File.Exists(path)) return;
        try
        {
            if (JsonSerializer.Deserialize(File.ReadAllBytes(path), PlainJson.Default.Selection) is not { } saved) return;
            last = resolve == null || saved.Game == null ? saved : saved with { Game = resolve(saved.Game) };
            Restore(last);
        }
        // It is only a preference. Unreadable or held by another program, it leaves the first game selected.
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { }
    }

    private readonly Selection? last; // Where the player was when Sofaro ended.

    // The place Sofaro begins with. Hours gives what is known about every game now; it is asked again after every game and import.
    public void Begin(StartPlace start, Func<(IReadOnlyDictionary<string, Played> Hours, DateTimeOffset Now, TimeZoneInfo Zone)> hours)
    {
        this.hours = hours;
        if (!lists.KnowsHours) PlayedAgain();
        if (start == StartPlace.LastPlace && last != null)
        {
            Open(last);
            late = List != wanted;
        }
        // Before the first game all games are shown, and it stays that way after it: a row with one game would be no welcome.
        else if (start is StartPlace.Continue or StartPlace.MainMenu && lists.Of(GameLists.Continue, null).Length > 0) Go(null, GameLists.Continue);
        stood.Clear();
    }

    // The first picture. Until games.json was taken over, a library without any game shows it at once, while the import runs
    // behind it. A file that cannot be read holds up nothing: Problem says so, and the search for games goes on.
    public static GameList First(GameTable stored, bool untouched, string folder, int visibleRows, out string? problem, Func<string, string>? resolve = null)
    {
        problem = null;
        if (untouched && File.Exists(Path.Combine(folder, "games.json")))
        {
            try { return new(folder, visibleRows); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { problem = "games.json cannot be read."; }
        }
        return new(stored, folder, visibleRows, resolve);
    }

    // 10,000 games need about 4 MB.
    public const long LongestFile = 64 * 1024 * 1024;

    public static Game[] Read(string folder)
    {
        var path = Path.Combine(folder, "games.json");
        if (new FileInfo(path) is { Exists: true, Length: > LongestFile }) throw new InvalidDataException("games.json is too large.");
        Game[] games;
        try
        {
            games = JsonSerializer.Deserialize(File.ReadAllBytes(path), StrictJson.Default.GameArray) ?? [];
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"games.json {e.Path}: {e.Message}", e);
        }
        if (games.Length == 0) throw new InvalidDataException("games.json needs games.");
        var ids = new HashSet<string>();
        for (int i = 0; i < games.Length; i++)
        {
            var g = games[i];
            if (g == null || string.IsNullOrWhiteSpace(g.Id) || !ids.Add(g.Id) ||
                g.Arguments.Any(a => a == null) || g.Exclude?.Contains(null) == true || (g.Title != null && string.IsNullOrWhiteSpace(g.Title)))
                throw new InvalidDataException($"games.json entry {i + 1} ({g?.Id}): invalid game or duplicate id.");
        }
        return games;
    }

    // The result of an import. Filter, search and selected game stay. False when the selected game is gone;
    // then the game that took its place is selected. Resolve gives the id a game has now: the import can have joined it.
    // Renamed: it is the same game under a new id, so the saved selection has to be written again.
    public bool Renamed { get; private set; }

    public bool Replace(GameTable next, Func<string, string>? resolve = null)
    {
        var saved = Selection;
        if (resolve != null)
        {
            saved = saved with { Game = resolve(saved.Game) };
            if (before != null) before = before with { Game = resolve(before.Game) };
            foreach (var (there, game) in stood) stood[there] = resolve(game);
        }
        Renamed = saved.Game != Selection.Game;
        var stands = Stands;
        var (old, at) = (games, Count == 0 ? 0 : positions[index]);
        Fill(next);
        return Renew(saved, stands, () => Neighbour(old, at, resolve ?? (id => id)));
    }

    // The next game by title that is still here, otherwise the one before. For a place in another row than before.
    private int Neighbour(Game[] old, int at, Func<string, string> resolve)
    {
        var there = Enumerable.Range(0, Count).ToDictionary(row => this[row].Id, StringComparer.Ordinal);
        for (int i = at + 1; i < old.Length; i++) if (there.TryGetValue(resolve(old[i].Id), out int row)) return row;
        for (int i = Math.Min(at, old.Length) - 1; i >= 0; i--) if (there.TryGetValue(resolve(old[i].Id), out int row)) return row;
        return 0;
    }

    // After a game. The lists follow at once, and its game stays selected.
    public void PlayedAgain()
    {
        if (hours == null) return;
        var (known, now, zone) = hours();
        var (saved, stands) = (Selection, Stands);
        lists = lists.With(known, now, zone);
        Renew(saved, stands);
    }

    private void Fill(GameTable table)
    {
        (games, keys, plains, Consoles) = table;
        lists = table.Lists ?? new(table);
        if (hours == null) return;
        var (known, now, zone) = hours();
        lists = lists.With(known, now, zone);
    }

    // In the row, and in the whole list behind a search.
    private (int Row, int List) Stands => (index, Count == 0 ? 0 : Math.Max(0, Array.IndexOf(all, positions[index])));

    // The games or the hours are new, but nobody pressed anything. So the player stays in this console and list, and the selected
    // game stays in the row, also when it does not belong there any more: it goes when the player goes to another list.
    private bool Renew(Selection saved, (int Row, int List) stands, Func<int>? neighbour = null)
    {
        var from = (ConsoleFilter, List);
        // A mere result of a search through all games is no part of this list.
        string stays = saved.Game.Length > 0 && !(FewGames && Searching) ? saved.Game : before?.Game ?? "";
        // The console has lost its last game.
        if (ConsoleFilter != null && !Consoles.Contains(ConsoleFilter)) ConsoleFilter = null;
        int? game = lists.Place(stays);
        int[] of = lists.Of(late ? wanted : List, ConsoleFilter);
        if (late && game is { } here && of.Contains(here)) (List, late) = (wanted, false);
        else if (late) of = lists.Of(List, ConsoleFilter);
        if (of.Length == 0) of = lists.Of(List = GameLists.All, ConsoleFilter);
        Show(of, game, stands.List);
        Narrow();
        if (Return(saved)) return true;
        index = Math.Clamp(neighbour != null && from != (ConsoleFilter, List) ? neighbour() : stands.Row, 0, Math.Max(0, Count - 1));
        Reveal();
        return saved.Game.Length == 0;
    }

    private void Choose(string list)
    {
        wanted = list;
        List = lists.Of(list, ConsoleFilter).Length > 0 ? list : GameLists.All;
        late = false;
        Show(lists.Of(List, ConsoleFilter));
    }

    // Kept is a game that must be in the row, at this place if it does not belong there.
    private void Show(int[] list, int? kept = null, int at = 0)
    {
        all = kept is { } game && !list.Contains(game) ? [.. list.Take(at), game, .. list.Skip(at)] : list;
        place = null;
    }

    // Among the few games played last nobody looks for one of them. Who searches there means any game of this console.
    private bool FewGames => List is GameLists.Continue or GameLists.Recent;
    private bool Searching => Fold(Query).Length > 0;
    private int[] Field => FewGames ? lists.Of(GameLists.All, ConsoleFilter) : all;

    private void Narrow()
    {
        (string key, string plain) = (Fold(Query), Plain(Fold(Query)));
        positions = key.Length > 0 ? Field.Where(i => Fits(i, key, plain)).ToArray() : all;
        index = Math.Clamp(index, 0, Math.Max(0, Count - 1));
    }

    // Buttons

    // Goes round at the ends. A search is over then. False: there is nowhere to go.
    public bool NextConsole(int step) =>
        Consoles.Length > 0 && ToConsole(Round(Array.IndexOf(Consoles, ConsoleFilter) + 1 + step, Consoles.Length + 1), wanted);

    // One of those in Place, with the number of games that stands there: all of them. The first one means all consoles.
    public bool ToConsole(int at) => ToConsole(at, GameLists.All);
    private bool ToConsole(int at, string list) => at >= 0 && at <= Consoles.Length && Go(at == 0 ? null : Consoles[at - 1], list);

    // The same for the lists of this console. Empty ones are left out.
    public bool NextList(int step)
    {
        var filled = Line;
        return filled.Length > 1 && ToList(Round(Array.FindIndex(filled, one => one.Key == List) + step, filled.Length));
    }

    public bool ToList(int at)
    {
        var filled = Line;
        return at >= 0 && at < filled.Length && Go(ConsoleFilter, filled[at].Key);
    }

    // One of the genres in Place.
    public bool ToGenre(int at)
    {
        var genres = lists.GenresOf(ConsoleFilter);
        return at >= 0 && at < genres.Length && Go(ConsoleFilter, genres[at].Key);
    }

    // The lists above the row. A genre stands there only while it is open, at the end.
    private (string Key, string Name, int Count)[] Line =>
        GameLists.IsGenre(List) ? [.. lists.Filled(ConsoleFilter), (List, lists.NameOf(List), all.Length)] : lists.Filled(ConsoleFilter);

    private static int Round(int at, int count) => (at % count + count) % count;

    private bool Go(string? console, string list)
    {
        string? here = before?.Game ?? (Count > 0 ? Current.Id : null);
        if (here != null) stood[(ConsoleFilter, List)] = here;
        Query = "";
        before = null;
        ConsoleFilter = console;
        Choose(list);
        Narrow();
        // Where the player stood there before. Otherwise the same game, but a list in the order of the days begins with its first one.
        int at = Find(stood.GetValueOrDefault((ConsoleFilter, List)));
        if (at < 0 && Alphabetical) at = Find(here);
        index = Math.Max(0, at);
        top = Math.Max(0, index - rows + 1);
        return true;
    }

    private int Find(string? game) => game == null ? -1 : Array.FindIndex(positions, i => games[i].Id == game);

    // In a list that is not in the order of the titles a letter is no place, so it goes ten games on.
    public bool Alphabetical => FewGames && Searching || GameLists.Alphabetical(List);
    public void Far(int direction)
    {
        if (Alphabetical) NextLetter(direction);
        else Move(Math.Sign(direction) * FarStep);
    }

    // Another game of the row, whichever. The last ten played are no choice, so from there it goes to all of this console.
    public void Random(Random dice)
    {
        if (List == GameLists.Continue) Go(ConsoleFilter, GameLists.All);
        if (Count < 2) return;
        int target = dice.Next(Count - 1);
        Move((target < index ? target : target + 1) - index);
    }

    // Back to a place from another time, with its console and its list. The game comes first: what does not fit it any more is left.
    // False when the library does not have it. Then only the console and the list are taken.
    public bool Open(Selection saved)
    {
        string list = saved.List ?? GameLists.All;
        string? console = saved.Console is null or AllConsoles || !Consoles.Contains(saved.Console) ? null : saved.Console;
        if (console != ConsoleFilter || list != wanted)
        {
            ConsoleFilter = console;
            Choose(list);
            Narrow();
        }
        if (Return(saved))
        {
            Keep();
            return true;
        }
        if (saved.Game == null || lists.Place(saved.Game) is not { } game) return false;
        if (ConsoleFilter != null && Core.Consoles.Of(games[game]) != ConsoleFilter)
        {
            ConsoleFilter = null;
            Choose(wanted);
        }
        Query = "";
        before = null;
        ShowWith(game);
        Narrow();
        return Return(saved);
    }

    // A game that does not belong to this list, until the player goes on to another one.
    private void ShowWith(int game)
    {
        var list = lists.Of(List, ConsoleFilter);
        Show(list, game, GameLists.Alphabetical(List) ? list.Count(i => i < game) : 0);
    }

    public GamePlace Place
    {
        get
        {
            if (place != null) return place;
            var filled = Line;
            var genres = lists.GenresOf(ConsoleFilter);
            if (filled.Length == 0) filled = [(GameLists.All, lists.NameOf(GameLists.All), 0)];
            (string Name, int Count)[] consoles = [("All consoles", games.Length), .. lists.ConsoleCounts.Select(one => (Core.Consoles.Shown(one.Name), one.Count))];
            int list = Array.FindIndex(filled, one => one.Key == List);
            // With a game that stays although it does not belong there any more.
            return place = new(consoles, ConsoleFilter == null ? 0 : 1 + Array.IndexOf(Consoles, ConsoleFilter),
                [.. filled.Select((one, i) => (one.Name, i == list ? all.Length : one.Count))], Math.Max(0, list))
            {
                Genres = [.. genres.Select(one => (one.Name, one.Count))], Genre = Array.FindIndex(genres, one => one.Key == List),
                Keys = [.. filled.Select(one => one.Key)], Among = lists.NameOf(FewGames ? GameLists.All : List)
            };
        }
    }

    // For the main menu. The lists know their own order: the last one played first, and the one that waits longest.
    private (GameLists From, WorldView[] Views)? worlds;
    public WorldView[] Worlds
    {
        get
        {
            if (worlds is { } known && ReferenceEquals(known.From, lists)) return known.Views;
            WorldGame? Offer(int? at) => at is { } i ? new(games[i].Id, games[i].Title ?? games[i].Id, Core.Consoles.Of(games[i])) : null;
            WorldView View(World world, int count, string[] consoles)
            {
                bool Here(string console) => WorldView.Of(console) == world;
                int? last = lists.First(GameLists.Continue, Here);
                return new(world, count, consoles, Offer(last), Offer(lists.First(GameLists.LongAgo, Here, but: last)));
            }
            var views = lists.ConsoleCounts.GroupBy(one => WorldView.Of(one.Name)).OrderBy(group => group.Key).Select(group =>
                View(group.Key, group.Sum(one => one.Count), [.. group.Select(one => one.Name)])).ToArray();
            worlds = (lists, views);
            return views;
        }
    }

    public string? LastPlayed => lists.Of(GameLists.Continue, null) is { Length: > 0 } all ? games[all[0]].Id : null;
    public Game? GameOf(string id) => Array.Find(games, game => game.Id == id);
    public int CountOf(string console) => lists.ConsoleCounts.FirstOrDefault(one => one.Name == console).Count;

    // The game that stands for a console: the one that was played last, as in Lumen. Hours without a day count after those with one, and without any it is the first game.
    // Never another one because of its cover: a game without a cover is a matter for the search.
    public Game? Face(string console)
    {
        foreach (var list in new[] { GameLists.Recent, GameLists.Most, GameLists.All })
            if (lists.Of(list, console) is { Length: > 0 } rows) return games[rows[0]];
        return null;
    }

    // The same in words.
    public string Where => InWords(List);
    private string InWords(string list) => ConsoleFilter == null ? lists.NameOf(list) : list == GameLists.All ? ConsoleFilter : $"{ConsoleFilter} · {lists.NameOf(list)}";

    // What a search looks through, and how many games that are.
    public string SearchedIn => InWords(FewGames ? GameLists.All : List);
    public int Searched => Field.Length;

    internal static string Fold(string value)
    {
        if (Ascii.IsValid(value)) return value.ToUpperInvariant();
        var result = new StringBuilder(value.Length);
        // Not every string is valid text, and one title must never keep Sofaro from starting.
        try { value = value.Normalize(NormalizationForm.FormD); }
        catch (ArgumentException) { }
        foreach (char ch in value)
            if (char.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) result.Append(ch);
        return result.ToString().ToUpperInvariant();
    }

    // Letters that are written as two on a keyboard without them.
    private static string Spelled(char folded) => folded switch
    {
        'ß' or 'ẞ' => "SS", 'Æ' => "AE", 'Œ' => "OE", 'Ø' => "O", 'Ł' => "L",
        _ => char.IsLetterOrDigit(folded) ? folded.ToString() : ""
    };

    // From a folded text.
    internal static string Plain(string folded)
    {
        if (folded.All(char.IsAsciiLetterOrDigit)) return folded;
        var result = new StringBuilder(folded.Length);
        foreach (char ch in folded) result.Append(Spelled(ch));
        return result.ToString();
    }

    public int Index => index;
    public int Count => positions.Length;
    public Game this[int position] => games[positions[position]];
    public Game Current => this[index];
    public Selection Selection => new("home", ConsoleFilter ?? AllConsoles, wanted, Count == 0 ? "" : Current.Id, top);
    public IEnumerable<Game> Visible => positions.Skip(top).Take(rows).Select(i => games[i]);

    public IReadOnlyList<int> Filter(string? console, string? genre)
    {
        var saved = Selection;
        ConsoleFilter = console;
        Choose(genre != null ? GameLists.Genre + genre : GameLists.IsGenre(wanted) ? GameLists.All : wanted);
        Narrow();
        Restore(saved);
        return positions;
    }

    public IReadOnlyList<int> Search(string text)
    {
        var saved = Selection;
        // A search without a result has no selection, and a cleared one goes back to where it began, or to the game the player chose in it.
        if (Query.Length == 0 && text.Length > 0 && Count > 0) before = saved;
        else if (Query.Length > 0 && text.Length == 0 && before != null) saved = before;
        if (text.Length == 0) before = null;
        Query = text;
        late = false;
        // The game the player chose in it can be one that this list does not have.
        if (text.Length == 0 && lists.Place(saved.Game) is { } chosen && !all.Contains(chosen)) ShowWith(chosen);
        Narrow();
        Restore(saved);
        return positions;
    }

    private bool Fits(int i, string key, string plain) =>
        keys[i].Contains(key, StringComparison.Ordinal) || plain.Length > 0 && plains[i].Contains(plain, StringComparison.Ordinal);

    // The best places in the list for a short list of results: the title begins with the text, then a word of it, then the rest.
    public int[] Best(int most)
    {
        (string key, string plain) = (Fold(Query), Plain(Fold(Query)));
        if (key.Length == 0) return [.. Enumerable.Range(0, Math.Min(most, Count))];
        List<int>[] ranks = [[], [], []];
        for (int at = 0; at < positions.Length && ranks[0].Count < most; at++)
        {
            int i = positions[at];
            int rank = keys[i].StartsWith(key, StringComparison.Ordinal) || plain.Length > 0 && plains[i].StartsWith(plain, StringComparison.Ordinal) ? 0
                : WordBegins(keys[i], key, plain) ? 1 : 2;
            if (ranks[rank].Count < most) ranks[rank].Add(at);
        }
        return [.. ranks.SelectMany(rank => rank).Take(most)];
    }

    private static bool WordBegins(string title, string key, string plain)
    {
        for (int at = 1; at < title.Length; at++)
        {
            if (!char.IsLetterOrDigit(title[at]) || char.IsLetterOrDigit(title[at - 1])) continue;
            if (string.CompareOrdinal(title, at, key, 0, key.Length) == 0) return true;
            // The same without the signs between.
            int typed = 0;
            for (int i = at; i < title.Length && typed < plain.Length; i++)
            {
                var letters = Spelled(title[i]);
                int same = Math.Min(letters.Length, plain.Length - typed);
                if (string.CompareOrdinal(letters, 0, plain, typed, same) != 0) break;
                typed += same;
            }
            if (plain.Length > 0 && typed == plain.Length) return true;
        }
        return false;
    }

    // Which characters lead to a game when they are typed next. One look at the games that fit now, not one search for every key.
    public Func<char, bool> Next()
    {
        (string key, string plain) = (Fold(Query), Plain(Fold(Query)));
        HashSet<char> next = [], letters = [];
        foreach (int i in key.Length > 0 ? positions : Field)
        {
            After(keys[i], key, next);
            if (plain.Length > 0) After(plains[i], plain, letters);
        }
        // Only signs were typed. The next letter is searched for without them, in the whole list.
        if (plain.Length == 0) foreach (int i in Field) letters.UnionWith(plains[i]);
        return typed =>
        {
            var folded = Fold(typed.ToString());
            if (folded.Length == 0) return true;
            var spelled = Plain(folded);
            // A sign changes nothing in the plain search. It leads on only when it really follows in a title.
            return next.Contains(folded[0]) || spelled.Length > 0 && letters.Contains(spelled[0]);
        };

        static void After(string title, string text, HashSet<char> found)
        {
            for (int at = title.IndexOf(text, StringComparison.Ordinal); at >= 0 && at + text.Length < title.Length; at = title.IndexOf(text, at + 1, StringComparison.Ordinal))
                found.Add(title[at + text.Length]);
        }
    }

    public int Jump(char letter)
    {
        string prefix = Fold(letter.ToString());
        int target = Array.FindIndex(positions, i => keys[i].StartsWith(prefix, StringComparison.Ordinal));
        if (target >= 0) Move(target - index);
        return target;
    }

    public void NextLetter(int direction)
    {
        if (Count == 0 || direction == 0) return;
        direction = Math.Sign(direction);
        char Initial(int i) => keys[positions[i]].FirstOrDefault();
        int target = index;
        while (target + direction >= 0 && target + direction < Count &&
            Initial(target + direction) == Initial(index)) target += direction;
        target = (target + direction + Count) % Count;
        while (target > 0 && Initial(target - 1) == Initial(target)) target--;
        Move(target - index);
    }

    // False when the game is no longer in the list. Another one is selected then.
    public bool Return(Selection saved)
    {
        Restore(saved);
        return Count > 0 && Current.Id == saved.Game;
    }

    public void Restore(Selection saved)
    {
        index = Math.Max(0, Find(saved.Game));
        top = Math.Clamp((int)saved.Scroll, 0, Math.Max(0, Count - rows));
        Reveal();
    }

    private void Reveal() => top = Math.Clamp(top, Math.Max(0, index - rows + 1), index);

    public void Move(int direction)
    {
        if (Count == 0) return;
        int target = Math.Clamp(index + direction, 0, Count - 1);
        late = false;
        if (index == target) return;
        index = target;
        Reveal();
        Keep();
        Save();
    }

    // The selected game is the one the player wants, not only the first that fits. It stays when the search is cleared.
    public void Keep()
    {
        if (Query.Length > 0 && Count > 0) before = Selection;
    }

    // Also after Replace returned false. Otherwise the next start would look for the game that is gone.
    public void Save()
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(Selection, PlainJson.Default.Selection));
            File.Move(temp, path, overwrite: true);
        }
        // Every step saves. While the file is locked, each of them would leave one behind.
        finally { File.Delete(temp); }
    }
}

// What the buttons mean follows the setting once no button is held. The button that changed it keeps its meaning until then.
public sealed class SwapFollower
{
    public PadPlan Plan { get; private set; } = new();

    public void Frame(PadPlan setting, bool released)
    {
        if (released) Plan = setting;
    }
}

// One command per release, including a release after focus or input returns.
public sealed class PressGate
{
    // A controller that has just come tells what is held about 3 ms later, as if it had been pressed now. Nobody presses that soon.
    public const int CalmMs = 100;
    private long? came;
    private bool ready;
    private bool away = true, blocked; // Sofaro did not have the buttons in the last picture. And a reset that no release has ended yet.
    private LaunchState? pending;
    private string? about;
    // After a disconnect or a change of screen: nothing counts until everything is released.
    public void Reset()
    {
        ready = false;
        blocked = true;
        pending = null;
    }

    // A controller was connected.
    public void Came(long now)
    {
        Reset();
        came = now;
    }

    // Once per frame, before anything is pressed. True: what is held now was held before the controller came.
    public bool Calms(long now)
    {
        if (came is not { } then || now - then >= CalmMs) came = null;
        if (came != null) Reset();
        return came != null;
    }

    // Fresh: all that is held went down in front of Sofaro (PadWatch). The first picture after a start or a return can be long, and without
    // this a press inside of it would look like a button that was held before. Later pictures do not need it, and it would count twice.
    public bool Press(bool enabled, bool released, bool fresh = false)
    {
        var pressed = enabled && !released && (ready || away && fresh && !blocked);
        ready = enabled && released;
        away = !enabled;
        blocked &= !released;
        return pressed;
    }

    // Launch on release. A late answer must never be applied to a different screen.
    // Nor to another game: subject is the selected one, and a search can put a game under a button that is still held.
    public bool Confirm(LaunchState state, bool enabled, bool released, bool acceptPressed, string? subject = null)
    {
        if (!enabled || pending != state || about != subject) pending = null;
        if (enabled && acceptPressed) (pending, about) = (state, subject);
        if (!released || pending == null) return false;
        pending = null;
        return true;
    }
}
