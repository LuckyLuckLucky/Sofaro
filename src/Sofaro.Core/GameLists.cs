namespace Sofaro.Core;

// What the lists know about the hours of a game. Last is the last day it really ran, empty for hours that came without a date.
public readonly record struct Played(TimeSpan Total, DateTimeOffset? Last)
{
    // By the id every game has now, with the hours of all that were joined into it and those from before Sofaro.
    // Owner gives that id for one from the log.
    public static Dictionary<string, Played> Of(PlayHistory history, Func<string, string> owner, IReadOnlyDictionary<string, PlayTime> before, DateTimeOffset now)
    {
        var all = new Dictionary<string, Played>(StringComparer.Ordinal);
        foreach (var id in history.Games) Add(owner(id), history.Of(id)!.Value.Total, history.Ran(id, now));
        foreach (var (id, time) in before) Add(id, time.Total, time.Last);
        return all;

        void Add(string id, TimeSpan? total, DateTimeOffset? last)
        {
            var old = all.GetValueOrDefault(id);
            all[id] = new(old.Total + (total ?? TimeSpan.Zero), PlayHistory.Later(old.Last, last, now));
        }
    }
}

// Which games stand in which list, and in which order. It never changes: after a game or an import there is a new one.
// Every list is worked out for all consoles once, so that changing the console or the list only leaves games out.
// The rules follow Lumen 1.5 (Library.cs), the borders are those of tasks/081.
public sealed class GameLists
{
    // Written to selection.json. Never rename one. "games" is what every older Sofaro wrote.
    public const string All = "games", Continue = "continue", Recent = "recent", New = "new", Favourites = "favourites", Quick = "quick",
        Started = "started", LongAgo = "longago", Most = "most", Updates = "updates", Own = "list:", Genre = "genre:";

    // The list of the player that is the favourites. The import from Lumen writes the same name.
    public const string FavouriteList = "Favourites";

    public const int MostContinue = 10, MostRecent = 50, NewDays = 30, NewPerConsole = 30, QuickMinutes = 5 * 60, LongDays = 90, StartedDays = 365, FirstDays = 2;
    private static readonly TimeSpan LeastStarted = TimeSpan.FromMinutes(30), LeastPlayed = TimeSpan.FromMinutes(1);

    // Sofaro has no mark of its own for a finished game. A list of the player with one of these names is one, as in Lumen.
    private static readonly HashSet<string> Finished = new(StringComparer.OrdinalIgnoreCase) { "Finished", "Beaten", "Completed", "Durchgespielt", "Abgeschlossen", "Beendet" };

    private static readonly (string Key, string Name)[] Fixed = [(Continue, "Continue"), (All, "All games"), (Recent, "Recently played"), (New, "New"), (Favourites, "Favourites"),
        (Quick, "Quick play"), (Started, "Started"), (LongAgo, "Not played for long"), (Most, "Most played"), (Updates, "Updates available")];

    private readonly GameTable table;
    private readonly int[] consoleOf, consoleCounts; // The place of the console of every game, and how many games each has.
    private readonly Dictionary<string, int> places;
    private readonly bool[] finished;
    private readonly Dictionary<string, int[]> lists; // Those that do not follow from the hours.
    private readonly Dictionary<string, int[]> played = new(StringComparer.Ordinal);
    private readonly (string Key, string Name)[] order;
    private readonly string[] genres;

    // A table without a library, like games.json at the first start, has only the lists that follow from the hours.
    public GameLists(GameTable games) : this(games, LibrarySnapshot.Empty, _ => null, default) { }

    // Main: how long the main story takes, in minutes. Today: the day of the player, as for StoredGame.Added.
    // This is the slow part, so it belongs on a worker.
    public GameLists(GameTable games, LibrarySnapshot library, Func<string, int?> main, DateOnly today, string favourites = FavouriteList, IEnumerable<string>? updates = null)
    {
        table = games;
        places = new(games.Games.Length, StringComparer.Ordinal);
        for (int i = 0; i < games.Games.Length; i++) places.TryAdd(games.Games[i].Id, i);
        var consoles = games.Consoles.Select((name, place) => (name, place)).ToDictionary(one => one.name, one => one.place, StringComparer.Ordinal);
        consoleOf = [.. games.Games.Select(game => consoles[Consoles.Of(game)])];
        consoleCounts = new int[games.Consoles.Length];
        foreach (int console in consoleOf) consoleCounts[console]++;

        lists = new(StringComparer.Ordinal) { [All] = [.. Enumerable.Range(0, games.Games.Length)], [New] = NewGames(library, today) };
        lists[Quick] = [.. lists[All].Where(i => main(games.Games[i].Id) is > 0 and <= QuickMinutes)];
        lists[Updates] = [.. (updates ?? []).Select(id => places.GetValueOrDefault(id, -1)).Where(i => i >= 0).Distinct().Order()];
        finished = new bool[games.Games.Length];
        var resolve = library.Resolver();
        // The favourites of the other profiles are none of the business of this one.
        var own = library.Lists.Where(entry => entry.List == favourites || entry.List != FavouriteList && !entry.List.StartsWith(Profiles.ListMark, StringComparison.Ordinal)).GroupBy(entry => entry.List, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase).ThenBy(group => group.Key, StringComparer.Ordinal).ToArray();
        foreach (var group in own)
        {
            // The order of the table is that of the titles.
            int[] rows = [.. group.Select(entry => places.GetValueOrDefault(resolve(entry.GameId), -1)).Where(i => i >= 0).Distinct().Order()];
            lists[group.Key == favourites ? Favourites : Own + group.Key] = rows;
            if (Finished.Contains(group.Key)) foreach (int i in rows) finished[i] = true;
        }
        // One list for each kind of game. A library has a few dozen different lines, so each is taken apart once.
        var kinds = games.Games.Select(game => game.Genre ?? "").Distinct(StringComparer.Ordinal).ToDictionary(line => line, Genres.Of, StringComparer.Ordinal);
        var rowsOf = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < games.Games.Length; i++)
            foreach (var kind in kinds[games.Games[i].Genre ?? ""])
            {
                if (!rowsOf.TryGetValue(kind, out var rows)) rowsOf[kind] = rows = [];
                rows.Add(i);
            }
        // In one spelling, whichever game came first, or the list the player stands in would have another name after a search.
        rowsOf = rowsOf.ToDictionary(one => char.ToUpperInvariant(one.Key[0]) + one.Key[1..].ToLowerInvariant(), one => one.Value, StringComparer.OrdinalIgnoreCase);
        genres = [.. rowsOf.Keys.OrderBy(kind => kind, StringComparer.OrdinalIgnoreCase)];
        foreach (var kind in genres) lists[Genre + kind] = [.. rowsOf[kind]];
        order = [.. Fixed, .. own.Where(group => group.Key != favourites).Select(group => (Own + group.Key, group.Key))];
    }

    private GameLists(GameLists old, IReadOnlyDictionary<string, Played> hours, DateTimeOffset now, TimeZoneInfo zone)
    {
        (table, places, consoleOf, consoleCounts, finished, lists, order, genres) = (old.table, old.places, old.consoleOf, old.consoleCounts, old.finished, old.lists, old.order, old.genres);
        var known = hours.Where(one => places.ContainsKey(one.Key)).Select(one => (At: places[one.Key], Time: one.Value)).ToArray();
        // A day in the future comes from a wrong clock. Such a game stands behind the others, or it would be the first one for years.
        var dated = known.Where(one => one.Time.Last != null).OrderBy(one => one.Time.Last > now).ThenByDescending(one => one.Time.Last).ThenBy(one => one.At)
            .Select(one => (one.At, one.Time.Total, Days: Math.Max(0, Day(now).DayNumber - Day(one.Time.Last!.Value).DayNumber))).ToArray();
        played[Continue] = played[Recent] = [.. dated.Select(one => one.At)];
        played[Started] = [.. dated.Where(one => one.Total >= LeastStarted && one.Days <= StartedDays && !finished[one.At]).Select(one => one.At)];
        played[LongAgo] = [.. dated.Where(one => one.Days > LongDays).Select(one => one.At).Reverse()];
        played[Most] = [.. known.Where(one => one.Time.Total >= LeastPlayed).OrderByDescending(one => one.Time.Total).ThenBy(one => one.At).Select(one => one.At)];

        DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
    }

    // A table from a worker can bring them along.
    public bool KnowsHours => played.Count > 0;

    // The same games after a game was played. Quick, because hardly any game of a library was ever played.
    public GameLists With(IReadOnlyDictionary<string, Played> hours, DateTimeOffset now, TimeZoneInfo zone) => new(this, hours, now, zone);

    // The newest of the last days, but nothing of the first import and nothing of the first search of a source: those are the whole
    // collection and not news. Such a search can be cut off by a game and go on after midnight, so its first two days count as one.
    private int[] NewGames(LibrarySnapshot library, DateOnly today)
    {
        if (library.Games.Length == 0) return [];
        var resolve = library.Resolver();
        // A game that was joined with an old one is not new.
        var added = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        foreach (var game in library.Games)
        {
            var id = resolve(game.Id);
            if (!added.TryGetValue(id, out var day) || game.Added < day) added[id] = game.Added;
        }
        var sources = library.Installations.Select(i => (Game: resolve(i.GameId), i.Source)).Distinct().ToLookup(one => one.Game, one => one.Source, StringComparer.Ordinal);
        // By the games that only this source knows. When it found one of the others is not written anywhere.
        var first = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        foreach (var game in sources)
            if (game.Count() == 1 && added.TryGetValue(game.Key, out var day) && (!first.TryGetValue(game.First(), out var known) || day < known)) first[game.First()] = day;
        var start = added.Values.Min();
        var fresh = new List<(int At, DateOnly Day)>();
        for (int i = 0; i < table.Games.Length; i++)
        {
            var id = table.Games[i].Id;
            if (added.TryGetValue(id, out var day) && After(start, day) && today.DayNumber - day.DayNumber is >= 0 and <= NewDays &&
                sources[id].Any(source => !first.TryGetValue(source, out var began) || After(began, day))) fresh.Add((i, day));
        }
        var taken = new int[consoleCounts.Length];
        return [.. fresh.OrderByDescending(one => one.Day).ThenBy(one => one.At).Where(one => taken[consoleOf[one.At]]++ < NewPerConsole).Select(one => one.At)];

        static bool After(DateOnly began, DateOnly day) => day.DayNumber - began.DayNumber >= FirstDays;
    }

    // In these the games stand by their titles, so a letter is a place in them.
    public static bool Alphabetical(string list) => list is All or Favourites or Quick or Updates || list.StartsWith(Own, StringComparison.Ordinal) || IsGenre(list);
    public static bool IsGenre(string list) => list.StartsWith(Genre, StringComparison.Ordinal);

    public int? Place(string game) => places.TryGetValue(game, out int place) ? place : null;

    // The games of one list and one console, as places in the table. Null means all consoles.
    public int[] Of(string list, string? console)
    {
        if (Whole(list) is not { } whole) return [];
        IEnumerable<int> rows = whole;
        if (console != null)
        {
            int wanted = Array.IndexOf(table.Consoles, console);
            rows = whole.Where(i => consoleOf[i] == wanted);
        }
        else if (list is not (Continue or Recent)) return whole;
        return [.. list switch { Continue => rows.Take(MostContinue), Recent => rows.Take(MostRecent), _ => rows }];
    }

    // The first game of a list whose console fits, however far down it stands. But is one that does not count.
    public int? First(string list, Func<string, bool> fits, int? but = null)
    {
        bool[] wanted = [.. table.Consoles.Select(fits)];
        foreach (int i in Whole(list) ?? []) if (i != but && wanted[consoleOf[i]]) return i;
        return null;
    }

    private int[]? Whole(string list) => lists.GetValueOrDefault(list) ?? played.GetValueOrDefault(list);

    // How many games every console has.
    public (string Name, int Count)[] ConsoleCounts => [.. table.Consoles.Select((name, place) => (name, consoleCounts[place]))];

    // The lists of one console that are not empty, in the order the player goes through them.
    public (string Key, string Name, int Count)[] Filled(string? console) =>
        [.. order.Select(list => (list.Key, list.Name, Count: Of(list.Key, console).Length)).Where(list => list.Count > 0)];

    // The kinds of games this console has. They do not stand in the line above the row, there are too many.
    public (string Key, string Name, int Count)[] GenresOf(string? console) =>
        [.. genres.Select(kind => (Key: Genre + kind, Name: kind, Count: Of(Genre + kind, console).Length)).Where(one => one.Count > 0)];

    public string NameOf(string list) => IsGenre(list) ? list[Genre.Length..] : order.FirstOrDefault(one => one.Key == list).Name ?? "All games";
}
