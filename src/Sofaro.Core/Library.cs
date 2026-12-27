namespace Sofaro.Core;

// The game library as plain values. Sources find games, the merge compares them with what is stored,
// and the store writes the difference in one transaction. None of them knows the others.

// Partial: the store is still loading it. Missing: the drive is there, the game is not. Offline: the drive is not there.
public enum InstallState { Ready, Partial, Missing, Offline }

// An import writes only its own launch method. The one the player set always wins and is never changed by an import.
public enum LaunchOrigin { Import, User }

public static class LibrarySources
{
    // Written to the database. Never rename one.
    public const string Steam = "steam", Local = "local", File = "file", Manual = "manual", Emulated = "emulated", Recomp = "recomp", Epic = "epic", Gog = "gog", Xbox = "xbox";

    // A launcher says which game it is, wherever it lies. Its folder can also be found by the search of the folders.
    public static bool IsStore(string source) => source is Epic or Gog or Xbox;

    // Its games lie in folders of their own, whoever put them there. Those of Steam and of the emulators have ways of their own.
    public static bool InFolders(string source) => source is Local or Recomp or Epic or Gog or Xbox;

    // Their keys are paths of this PC.
    public static bool HasPaths(string source) => source is Local or Emulated;

    // Only to compare: some keys are paths, and Windows takes those in any case.
    public static string Same(string source, string key) => HasPaths(source) ? key.ToUpperInvariant() : key;
}

public sealed record FoundLaunch(string Program, string[] Arguments, string? ProcessName = null,
    string[]? Exclude = null, bool ViaLauncher = false);

// SourceKey names the installation for good: the app id for Steam, the real path of the folder for a local game.
// Mark recognises a local game whose folder was moved. Without a launch the game is shown but cannot start.
// Held: its program is whole, but somebody writes one of its other files. A game that is known goes on being there then.
public sealed record FoundGame(string Source, string SourceKey, string Title, string Folder, InstallState State,
    FoundLaunch? Launch = null, string? Console = null, string? Genre = null, string? Mark = null, bool Held = false);

// Only a complete result may mark games as missing. Problem says in plain words why it is not complete. Facts: every state was
// checked at the game itself, so a game that is named as missing is gone, whatever else could not be read. Unfinished: something is still
// being copied, so there is more to find in a moment.
public sealed record SourceResult(string Source, bool Complete, FoundGame[] Games, string? Problem = null, bool Facts = false, bool Unfinished = false);

public interface IGameSource
{
    // For the line in the settings when it fails altogether.
    string Name => GetType().Name;

    // Reads only, on a worker. A broken file or a missing drive is a result, never an exception.
    SourceResult Read(CancellationToken stop);
}

// Title and Genre come from the import. What the player set wins, see Shown.
public sealed record StoredGame(string Id, string Title, DateOnly Added, string? Genre = null, string? UserTitle = null, bool Hidden = false,
    string? UserInstallation = null)
{
    public string Shown => UserTitle ?? Title;
}

// StandsFor is the installation of an entry of games.json whose game was found at this place. Everything that follows from it
// is worked out in LibraryPlaces and never stored.
public sealed record StoredInstallation(string Id, string GameId, string Source, string SourceKey, string Title, string Folder,
    InstallState State, DateOnly LastSeen, string? Console = null, string? Mark = null, string? UserConsole = null, bool Hidden = false,
    string? StandsFor = null);

// One per installation and origin.
public sealed record StoredLaunch(string InstallationId, LaunchOrigin Origin, FoundLaunch Launch);

public sealed record StoreEntry(string Store, string StoreId, string GameId);

// OldId was joined into GameId. This row is all a join writes: installations and store entries keep their own game,
// so undoing it means removing the row. Only games that stand for themselves are joined into another one, so there is never a
// circle. The other one can be joined itself: a found place joins the game of its own entry.
public sealed record GameAlias(string OldId, string GameId);

// The player said that these two places are not the same game, so nothing that Sofaro works out by itself may join them. A place is named
// by its source and its key and not by its row, because a row can be made anew when the game is installed again.
// Only made by Of: always in one order, and paths in one case, so a pair is there once.
public sealed record ApartPair(string Source, string Key, string OtherSource, string OtherKey)
{
    public (string Source, string Key) One => (Source, Key);
    public (string Source, string Key) Other => (OtherSource, OtherKey);

    public static (string Source, string Key) Name(string source, string key) => (source, LibrarySources.Same(source, key));

    // Null for a place and itself.
    public static ApartPair? Of((string Source, string Key) a, (string Source, string Key) b)
    {
        int order = string.CompareOrdinal(a.Source, b.Source) is not 0 and var by ? by : string.CompareOrdinal(a.Key, b.Key);
        return order == 0 ? null : order < 0 ? new(a.Source, a.Key, b.Source, b.Key) : new(b.Source, b.Key, a.Source, a.Key);
    }
}

// What the player set for one game, by its name in GameOptionNames. A new option needs no new format of the library. One that this Sofaro does
// not know stays as it is.
public sealed record StoredOption(string GameId, string Name, string Value)
{
    public OptionKey Key => new(GameId, Name);
}

public readonly record struct OptionKey(string GameId, string Name);

// The whole library in memory. Order has no meaning.
public sealed record LibrarySnapshot(StoredGame[] Games, StoredInstallation[] Installations, StoredLaunch[] Launches,
    StoreEntry[] Entries, GameAlias[] Aliases)
{
    public static readonly LibrarySnapshot Empty = new([], [], [], [], []);

    // games.json was taken over. It happens once, so later changes to that file never reach the library.
    public bool FileTaken { get; init; }

    // Which game is in which list of the player. A joined game keeps its own rows, so ask with the id it stands for.
    public ListEntry[] Lists { get; init; } = [];

    // Which game of a database the player said it is. A joined game keeps its own, and the one of the game the player sees counts.
    public DatabaseChoice[] Choices { get; init; } = [];

    // What the player has separated.
    public ApartPair[] Apart { get; init; } = [];

    // What the player set for one game. A joined game keeps its own, and the one of the game the player sees counts.
    public StoredOption[] Options { get; init; } = [];

    // The library after a change, without reading the file again. It also holds when saving failed.
    public LibrarySnapshot With(LibraryChange change)
    {
        if (change.IsEmpty) return this;
        return new(Replaced(Games, change.Games, g => g.Id), Replaced(Installations, change.Installations, i => i.Id),
            Replaced([.. Launches.Where(l => l.Origin != LaunchOrigin.User || change.OwnLaunchesGone?.Contains(l.InstallationId) != true)],
                change.Launches, l => (l.InstallationId, l.Origin)), Replaced(Entries, change.Entries, e => (e.Store, e.StoreId)),
            Replaced([.. Aliases.Where(a => !change.AliasesGone.Contains(a.OldId))], change.Aliases, a => a.OldId))
        {
            FileTaken = FileTaken || change.TakesFile,
            Lists = change.Lists.Length + change.ListsGone.Length == 0 ? Lists : [.. Lists.Except(change.ListsGone).Union(change.Lists)],
            Choices = Replaced(change.ChoicesGone.Length == 0 ? Choices : [.. Choices.Where(c => !change.ChoicesGone.Contains(c.Key))], change.Choices, c => c.Key),
            Apart = change.Apart.Length + change.ApartGone.Length == 0 ? Apart : [.. Apart.Except(change.ApartGone).Union(change.Apart)],
            Options = Replaced(change.OptionsGone.Length == 0 ? Options : [.. Options.Where(o => !change.OptionsGone.Contains(o.Key))], change.Options, o => o.Key)
        };

        static T[] Replaced<T, TKey>(T[] rows, T[] news, Func<T, TKey> key) where TKey : notnull
        {
            if (news.Length == 0) return rows;
            var all = rows.ToDictionary(key);
            foreach (var row in news) all[key(row)] = row;
            return [.. all.Values];
        }
    }

    // An installation whose game was found somewhere else names the place that took over: "moved:<own id>><id of that place>".
    // Without a second id the game is gone and another one lies in its folder.
    public const string Moved = "moved:";

    // The installation an id stands for now. A correction can be on its way while an import finds the game in its new place.
    public StoredInstallation? Installation(string? id)
    {
        for (int i = 0; i <= Installations.Length; i++)
        {
            if (Installations.FirstOrDefault(place => place.Id == id) is not { } found) return null;
            // The ids of games.json are written by the player and can look like anything.
            int next = found.Source != LibrarySources.File && found.SourceKey.StartsWith(Moved, StringComparison.Ordinal) ? found.SourceKey.IndexOf('>') : -1;
            if (next < 0) return found;
            id = found.SourceKey[(next + 1)..];
        }
        return null;
    }

    // Answers which game an id stands for now. Covers, history and an open session may still use the id of a joined game.
    public Func<string, string> Resolver()
    {
        var joined = Aliases.ToDictionary(alias => alias.OldId, alias => alias.GameId, StringComparer.Ordinal);
        return id =>
        {
            for (int i = 0; i < joined.Count && joined.TryGetValue(id, out var next); i++) id = next;
            return id;
        };
    }
}

// Complete rows to add or to replace by their key. Rows that are not named stay as they are, so nothing is ever
// deleted by leaving it out. Two things can be taken back: a join, by its old id, and a launch method the player
// set, by its installation.
public sealed record LibraryChange(StoredGame[] Games, StoredInstallation[] Installations, StoredLaunch[] Launches,
    StoreEntry[] Entries, GameAlias[] Aliases, string[] AliasesGone, string[]? OwnLaunchesGone = null)
{
    public static readonly LibraryChange None = new([], [], [], [], [], []);

    // Saved together with the games of games.json, or not at all.
    public bool TakesFile { get; init; }

    // Games put into a list of the player and taken out of one. Taken out first, so a row that is in both is there afterwards.
    public ListEntry[] Lists { get; init; } = [];
    public ListEntry[] ListsGone { get; init; } = [];

    // The same for answers about a database.
    public DatabaseChoice[] Choices { get; init; } = [];
    public ChoiceKey[] ChoicesGone { get; init; } = [];

    // And for what the player has separated.
    public ApartPair[] Apart { get; init; } = [];
    public ApartPair[] ApartGone { get; init; } = [];

    public StoredOption[] Options { get; init; } = [];
    public OptionKey[] OptionsGone { get; init; } = [];

    public bool IsEmpty => Games.Length + Installations.Length + Launches.Length + Entries.Length + Aliases.Length + AliasesGone.Length +
        (OwnLaunchesGone?.Length ?? 0) == 0 && !TakesFile && Lists.Length + ListsGone.Length + Choices.Length + ChoicesGone.Length + Apart.Length + ApartGone.Length + Options.Length + OptionsGone.Length == 0;

    // The same rows, one part for each game with everything that belongs to it. Games that are joined here are one part.
    // For what a search found: it takes back no join. The note about games.json is left out.
    public LibraryChange[] Parts(LibrarySnapshot library)
    {
        var parent = new Dictionary<string, string>(StringComparer.Ordinal);
        string Root(string id)
        {
            while (parent.TryGetValue(id, out var next) && next != id) id = next;
            return id;
        }
        foreach (var alias in Aliases) parent[Root(alias.OldId)] = Root(alias.GameId);
        var owners = library.Installations.Concat(Installations).GroupBy(i => i.Id, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.Last().GameId, StringComparer.Ordinal);
        string Of(string installation) => Root(owners.GetValueOrDefault(installation, installation));
        // A place names the entry it stands for, and that one can belong to another game. And it can take the folder of a game that
        // has just left it.
        var before = library.Installations.ToLookup(i => (i.Source, LibrarySources.Same(i.Source, i.SourceKey)), i => i.Id);
        foreach (var place in Installations)
            foreach (var near in before[(place.Source, LibrarySources.Same(place.Source, place.SourceKey))].Append(place.StandsFor).OfType<string>())
                if (Of(near) is var other && Root(place.GameId) is var own && own != other) parent[own] = other;
        var games = Games.ToLookup(g => Root(g.Id));
        var installations = Installations.ToLookup(i => Root(i.GameId));
        var launches = Launches.ToLookup(l => Of(l.InstallationId));
        var entries = Entries.ToLookup(e => Root(e.GameId));
        var aliases = Aliases.ToLookup(a => Root(a.OldId));
        var lists = Lists.ToLookup(l => Root(l.GameId));
        var listsGone = ListsGone.ToLookup(l => Root(l.GameId));
        var choices = Choices.ToLookup(c => Root(c.GameId));
        var choicesGone = ChoicesGone.ToLookup(c => Root(c.GameId));
        var options = Options.ToLookup(o => Root(o.GameId));
        var optionsGone = OptionsGone.ToLookup(o => Root(o.GameId));
        // A pair names places and no game. Every part with one of them gets it: twice does no harm, and if one part is refused, the other
        // place still has it.
        var old = library.Installations.GroupBy(i => i.Id, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.First(), StringComparer.Ordinal);
        var moved = Installations.SelectMany(i => new[] { i, old.GetValueOrDefault(i.Id) }.OfType<StoredInstallation>(), (i, at) => (Name: ApartPair.Name(at.Source, at.SourceKey), Part: Root(i.GameId))).ToLookup(pair => pair.Name, pair => pair.Part);
        ILookup<string, ApartPair> ByPart(ApartPair[] all) => all.SelectMany(pair => moved[pair.One].Concat(moved[pair.Other]).DefaultIfEmpty("").Distinct(), (pair, part) => (part, pair)).ToLookup(one => one.part, one => one.pair);
        var (apart, apartGone) = (ByPart(Apart), ByPart(ApartGone));
        return [.. games.Select(g => g.Key).Concat(installations.Select(g => g.Key)).Concat(launches.Select(g => g.Key)).Concat(entries.Select(g => g.Key)).Concat(aliases.Select(g => g.Key))
            .Concat(lists.Select(g => g.Key)).Concat(listsGone.Select(g => g.Key)).Concat(choices.Select(g => g.Key)).Concat(choicesGone.Select(g => g.Key)).Concat(options.Select(g => g.Key)).Concat(optionsGone.Select(g => g.Key)).Concat(apart.Select(g => g.Key)).Concat(apartGone.Select(g => g.Key)).Distinct()
            .Select(id => new LibraryChange([.. games[id]], [.. installations[id]], [.. launches[id]], [.. entries[id]], [.. aliases[id]], [])
                { Lists = [.. lists[id]], ListsGone = [.. listsGone[id]], Choices = [.. choices[id]], ChoicesGone = [.. choicesGone[id]], Apart = [.. apart[id]], ApartGone = [.. apartGone[id]], Options = [.. options[id]], OptionsGone = [.. optionsGone[id]] })];
    }

    public static LibraryChange Together(IReadOnlyList<LibraryChange> parts) => new([.. parts.SelectMany(p => p.Games)], [.. parts.SelectMany(p => p.Installations)],
        [.. parts.SelectMany(p => p.Launches)], [.. parts.SelectMany(p => p.Entries)], [.. parts.SelectMany(p => p.Aliases)], [.. parts.SelectMany(p => p.AliasesGone)])
        {
            Lists = [.. parts.SelectMany(p => p.Lists)], ListsGone = [.. parts.SelectMany(p => p.ListsGone)],
            Choices = [.. parts.SelectMany(p => p.Choices)], ChoicesGone = [.. parts.SelectMany(p => p.ChoicesGone)],
            Apart = [.. parts.SelectMany(p => p.Apart)], ApartGone = [.. parts.SelectMany(p => p.ApartGone)],
            Options = [.. parts.SelectMany(p => p.Options)], OptionsGone = [.. parts.SelectMany(p => p.OptionsGone)]
        };
}

// The change itself cannot be saved, now or later. Everything else can. An IOException of another kind says that the file cannot be used now.
public sealed class RefusedChange(string message, Exception? cause = null) : IOException(message, cause);

public interface ILibraryStore
{
    LibrarySnapshot Load();

    // One after the other, all or nothing.
    void Apply(params LibraryChange[] changes);
}
