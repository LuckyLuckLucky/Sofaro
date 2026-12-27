using Sofaro.Core;

namespace Sofaro.Application;

// The one place where the library changes. Every change is worked out on the newest library, under one lock:
// what the player corrects while an import runs stays, whichever ends first. Never called on the main thread,
// because a first import can hold the lock for some tenths of a second.
public sealed class LibraryBook(ILibraryStore store, LibrarySnapshot library)
{
    private readonly Lock gate = new();
    private LibrarySnapshot now = library;
    // What holds in this session and is not in the file yet. A later one can build on them, so they are saved together. The edit is
    // kept with its rows: a row is a whole game, and one bad value in it would stay in every later row of the same game.
    // A correction holds as a whole or not at all, of a search every game holds for itself. Seen is what the player corrected.
    private sealed record Waiting(Func<LibrarySnapshot, LibraryChange> Edit, LibraryChange Change, bool Search, LibrarySnapshot Seen);
    private readonly List<Waiting> owed = [];

    private volatile string? unsaved;

    // Why something holds only until Sofaro is closed. Null when everything is in the file. Never waits.
    public string? Unsaved => unsaved;

    public LibrarySnapshot Now
    {
        get { lock (gate) return now; }
    }

    // Problem is set while something could not be saved. It still holds for this session, and every later change tries again.
    // Changed also when something was taken back: then the player must no longer see it.
    public (bool Changed, string? Problem) Change(Func<LibrarySnapshot, LibraryChange> edit) => Change(edit, out _);

    // Refused: this change can never be saved, so it does not hold at all.
    public (bool Changed, string? Problem) Change(Func<LibrarySnapshot, LibraryChange> edit, out bool refused) => Change(edit, null, out refused);

    // For what a search found. Bad gets the titles of the games that can never be saved. All others are saved, with exactly the rows
    // that were decided for the whole search: decided again for a part of it, a copy could be taken for a moved game.
    public (bool Changed, string? Problem) Take(Func<LibrarySnapshot, LibraryChange> edit, List<string> bad) => Change(edit, bad, out _);

    private (bool Changed, string? Problem) Change(Func<LibrarySnapshot, LibraryChange> edit, List<string>? bad, out bool refused)
    {
        refused = false;
        lock (gate)
        {
            var news = new Waiting(edit, edit(now), bad != null, now);
            if (news.Change.IsEmpty && owed.Count == 0) return (false, null);
            try
            {
                store.Apply([.. owed.Select(one => one.Change), .. news.Change.IsEmpty ? Array.Empty<LibraryChange>() : [news.Change]]);
                owed.Clear();
                unsaved = null;
            }
            catch (IOException error)
            {
                // Not in a filter: that runs before the store has closed its transaction, and then nothing can be read.
                if (error is RefusedChange && Known() is { } state) return Sort(state, news, bad, out refused);
                unsaved = error.Message;
                if (!news.Change.IsEmpty) owed.Add(news);
            }
            now = now.With(news.Change);
            return (!news.Change.IsEmpty, unsaved);
        }
    }

    // For a change that must be saved or not happen at all: save throws, and the library stays as it was.
    internal void Change(Func<LibrarySnapshot, LibraryChange> edit, Action<LibraryChange> save)
    {
        lock (gate)
        {
            // The change can build on games that are not in the file yet, so those come first. If that fails, nothing happens.
            if (owed.Count > 0)
                try
                {
                    store.Apply([.. owed.Select(one => one.Change)]);
                    owed.Clear();
                    unsaved = null;
                }
                // One of them can never be saved. It must not stand in the way of this one either.
                catch (RefusedChange error)
                {
                    if (Known() is not { } state) throw;
                    Sort(state, new(_ => LibraryChange.None, LibraryChange.None, false, now), null, out _);
                    if (owed.Count > 0) throw new IOException(error.Message, error);
                }
            var change = edit(now);
            save(change);
            now = now.With(change);
        }
    }

    // What is really in the file. Null when nobody can say it now: then everything waits, and nothing is left out.
    private LibrarySnapshot? Known()
    {
        if (owed.Count == 0) return now;
        try { return store.Load(); }
        catch (Exception error) when (error is not OutOfMemoryException) { return null; }
    }

    // Something in it can never be saved, and kept with the others it would take everything from now on with it. So all are done
    // once more on what is really in the file, one after the other, and only what is bad is left out. It is gone from the memory too,
    // or the player would see something that is gone at the next start.
    private (bool Changed, string? Problem) Sort(LibrarySnapshot state, Waiting news, List<string>? bad, out bool refused)
    {
        var before = now;
        Waiting[] all = [.. owed, news];
        owed.Clear();
        List<string> problems = [];
        refused = false;
        foreach (var one in all)
        {
            List<string> titles = [], reasons = [];
            LibraryChange change;
            try { change = one.Search ? SameIds(one, state) : one.Edit(Followed(one.Seen, state)); }
            // It worked on the library of this session and not on the one in the file. Left in, it would hold up all others for ever.
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                refused |= ReferenceEquals(one, news) && !one.Search;
                problems.Add($"{(one.Search ? "Some of the games found" : "A change")} could not be saved. ({error.GetType().Name}: {error.Message})");
                continue;
            }
            if (change.IsEmpty) continue;
            state = Put(state, one with { Change = change }, titles, reasons);
            if (titles.Count == 0) continue;
            if (!ReferenceEquals(one, news)) problems.Add(one.Search ? NotSaved(titles) : reasons[0]);
            else if (bad != null) bad.AddRange(titles);
            else
            {
                refused = true;
                problems.Add(reasons[0]);
            }
        }
        if (owed.Count == 0) unsaved = null;
        else if (unsaved != null) problems.Add(unsaved);
        now = state;
        return (refused || !ReferenceEquals(before, now), problems.Count == 0 ? null : string.Join(" ", problems.Distinct()));
    }

    // Saves it, or lets it wait behind what waits already. The rows of a search are not decided again for a part of it: a copy could
    // be taken for a moved game. In halves, down to the games that are bad.
    private LibrarySnapshot Put(LibrarySnapshot state, Waiting one, List<string> titles, List<string> reasons)
    {
        if (owed.Count == 0)
            try
            {
                store.Apply(one.Change);
                return state.With(one.Change);
            }
            catch (RefusedChange error)
            {
                var parts = one.Search ? one.Change.Parts(state) : [];
                if (parts.Length < 2)
                {
                    titles.Add(TitleIn(one.Change, state));
                    reasons.Add(error.Message);
                    return state;
                }
                foreach (var half in new[] { parts[..(parts.Length / 2)], parts[(parts.Length / 2)..] })
                {
                    var rows = LibraryChange.Together(half);
                    state = Put(state, new(_ => rows, rows, true, state), titles, reasons);
                }
                return state;
            }
            catch (IOException error) { unsaved = error.Message; }
        owed.Add(one);
        return state.With(one.Change);
    }

    // A game that was left out can have been one with others that are still there. What the player wanted for it is for them.
    private static LibrarySnapshot Followed(LibrarySnapshot seen, LibrarySnapshot state)
    {
        var there = state.Games.Select(game => game.Id).ToHashSet(StringComparer.Ordinal);
        if (seen.Games.All(game => there.Contains(game.Id))) return state;
        var (before, now) = (seen.Resolver(), state.Resolver());
        List<GameAlias> next = [];
        foreach (var one in seen.Games.GroupBy(game => before(game.Id), StringComparer.Ordinal))
        {
            var left = there.Contains(one.Key) ? [now(one.Key)] : one.Where(game => there.Contains(game.Id)).Select(game => now(game.Id)).Distinct().Take(2).ToArray();
            if (left.Length == 1) next.AddRange(one.Where(game => !there.Contains(game.Id)).Select(game => new GameAlias(game.Id, left[0])));
        }
        return state with { Aliases = [.. state.Aliases, .. next] };
    }

    // A search is done again, and the player may have corrected its games already. So every place gets the id it had after this very
    // search, and its game too. Another search can have seen another game in the same folder.
    private static LibraryChange SameIds(Waiting search, LibrarySnapshot state)
    {
        var change = search.Edit(state);
        if (change.Installations.Length == 0) return change;
        Dictionary<(string, string), StoredInstallation> had = [];
        foreach (var place in search.Seen.With(search.Change).Installations) had[(place.Source, LibrarySources.Same(place.Source, place.SourceKey))] = place;
        var places = state.Installations.Select(place => place.Id).ToHashSet(StringComparer.Ordinal);
        var known = state.Games.Select(game => game.Id).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, string> placeNow = new(StringComparer.Ordinal), gameNow = new(StringComparer.Ordinal);
        HashSet<string> wanted = new(StringComparer.Ordinal);
        foreach (var place in change.Installations)
        {
            if (places.Contains(place.Id) || !had.TryGetValue((place.Source, LibrarySources.Same(place.Source, place.SourceKey)), out var old) || !places.Add(old.Id)) continue;
            placeNow[place.Id] = old.Id;
            if (!known.Contains(place.GameId) && !known.Contains(old.GameId) && !gameNow.ContainsKey(place.GameId) && wanted.Add(old.GameId)) gameNow[place.GameId] = old.GameId;
        }
        // Two games can take the id of each other. One that keeps its own id keeps it, and then nobody else can have it.
        for (bool again = true; again;)
        {
            again = false;
            foreach (var game in change.Games)
                if (!gameNow.ContainsKey(game.Id) && gameNow.FirstOrDefault(pair => pair.Value == game.Id) is { Key: { } other }) again |= gameNow.Remove(other);
        }
        if (placeNow.Count == 0) return change;
        string Place(string id) => placeNow.GetValueOrDefault(id, id);
        string Game(string id) => gameNow.GetValueOrDefault(id, id);
        string? PlaceOrNone(string? id) => id == null ? null : Place(id);
        return change with
        {
            Games = [.. change.Games.Select(g => g with { Id = Game(g.Id), UserInstallation = PlaceOrNone(g.UserInstallation) })],
            Installations = [.. change.Installations.Select(i => i with { Id = Place(i.Id), GameId = Game(i.GameId), StandsFor = PlaceOrNone(i.StandsFor) })],
            Launches = [.. change.Launches.Select(l => l with { InstallationId = Place(l.InstallationId) })],
            Entries = [.. change.Entries.Select(e => e with { GameId = Game(e.GameId) })],
            Aliases = [.. change.Aliases.Select(a => new GameAlias(Game(a.OldId), Game(a.GameId)))],
            Lists = [.. change.Lists.Select(l => l with { GameId = Game(l.GameId) })],
            Choices = [.. change.Choices.Select(c => c with { GameId = Game(c.GameId) })],
            Options = [.. change.Options.Select(o => o with { GameId = Game(o.GameId) })]
        };
    }

    // What a search found, as it is called there. When only its program is new, the library knows the title.
    private static string TitleIn(LibraryChange change, LibrarySnapshot library) =>
        change.Games.FirstOrDefault()?.Title ?? change.Installations.FirstOrDefault()?.Title ??
        (change.Launches.FirstOrDefault() is { } launch ? library.Installations.FirstOrDefault(i => i.Id == launch.InstallationId)?.Title : null) ?? "One game";

    public static string NotSaved(IReadOnlyList<string> titles) =>
        string.Join(", ", titles.Take(3).Select(title => $"\"{title}\"")) + (titles.Count > 3 ? $" and {titles.Count - 3} more" : "") + " could not be saved.";
}
