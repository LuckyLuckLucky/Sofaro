namespace Sofaro.Core;

// What the player can correct. Each is a pure function of the library, so it can be applied to the newest one: also when an
// import has joined the game or moved the installation meanwhile. Then the change is for what is there now.
// A game that is gone meanwhile gives no change.
public static class LibraryEdits
{
    public const int LongestTitle = 120;

    // Null or the imported title means automatic.
    public static LibraryChange Title(LibrarySnapshot library, string game, string? title)
    {
        title = PlainText.Clean(title?.Trim());
        // Never in the middle of a sign that needs two places.
        if (title?.Length > LongestTitle) title = title[..(char.IsHighSurrogate(title[LongestTitle - 1]) ? LongestTitle - 1 : LongestTitle)].TrimEnd();
        return Game(library, game, g => g with { UserTitle = title is null or "" || title == g.Title ? null : title });
    }

    public static LibraryChange Hide(LibrarySnapshot library, string game, bool hidden) => Game(library, game, g => g with { Hidden = hidden });

    // The player has taken folders off their list. What was found there is gone for Sofaro, also while the drive is away. A place inside of a folder that
    // is still on the list stays, and a search that finds it by itself brings it back. Hours, saves and all else stay with the game.
    // Source: only that one. The others lose such a place by themselves at the next search, and can find it again in a folder of their own.
    public static LibraryChange Leave(LibrarySnapshot library, string[] folders, string[] still, string? source = null)
    {
        StoredInstallation[] gone = [.. library.Installations.Where(one => one.State != InstallState.Missing && (source == null || one.Source == source) && Left(one, folders, still)).Select(one => one with { State = InstallState.Missing })];
        return gone.Length == 0 ? LibraryChange.None : LibraryChange.None with { Installations = gone };
    }

    // The library as a search may know it: without what lies in a folder that was taken off.
    public static LibrarySnapshot Without(LibrarySnapshot library, string[] folders, string[] still) =>
        folders.Length == 0 ? library : library with { Installations = [.. library.Installations.Where(one => !Left(one, folders, still))] };

    private static bool Left(StoredInstallation one, string[] folders, string[] still)
    {
        return one.Source is LibrarySources.Local or LibrarySources.Emulated or LibrarySources.Recomp && In(folders) && !In(still);
        bool In(string[] all) => all.Any(folder => one.Folder.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    // Into a list of the player or out of it. A game that was joined into this one brings its own rows, so all of them go.
    public static LibraryChange Listed(LibrarySnapshot library, string game, string list, bool inside)
    {
        var resolve = library.Resolver();
        game = resolve(game);
        if (library.Games.All(g => g.Id != game)) return LibraryChange.None;
        ListEntry[] there = [.. library.Lists.Where(entry => entry.List == list && resolve(entry.GameId) == game)];
        return !inside ? LibraryChange.None with { ListsGone = there } : there.Length > 0 ? LibraryChange.None : LibraryChange.None with { Lists = [new(list, game)] };
    }

    // One that is gone meanwhile gives no change: an earlier choice stays.
    public static LibraryChange StartFrom(LibrarySnapshot library, string game, string? installation) =>
        installation == null ? Game(library, game, g => g with { UserInstallation = null })
            : library.Installation(installation) is { } place ? Game(library, game, g => g with { UserInstallation = place.Id }) : LibraryChange.None;

    public static LibraryChange Console(LibrarySnapshot library, string installation, string? console)
    {
        if (library.Installation(installation) is not { } old) return LibraryChange.None;
        var places = new LibraryPlaces(library);
        // The other places of the same folder must not say something else afterwards.
        StoredInstallation[] all = [old, .. places.Neighbours(old)];
        StoredInstallation[] changed = [.. all.Select(one => (one, Next: one with { UserConsole = one.Id != old.Id || console == places.FoundShelf(old) ? null : console })).Where(pair => pair.one != pair.Next).Select(pair => pair.Next)];
        return changed.Length == 0 ? LibraryChange.None : LibraryChange.None with { Installations = changed };
    }

    // Null means automatic again.
    // Folder is where the installation was when the player chose: an import can have found it somewhere else meanwhile.
    public static LibraryChange Program(LibrarySnapshot library, string installation, string? program, string? folder = null)
    {
        if (library.Installation(installation) is not { } place) return LibraryChange.None;
        if (program != null && folder != null) program = LibraryPlaces.Moved(new(program, []), folder, place.Folder).Program;
        var places = new LibraryPlaces(library);
        var (found, chosen) = (places.Found(place)?.Program, places.Chosen(place)?.Program);
        if (program == null || program == found)
            return chosen == null ? LibraryChange.None : LibraryChange.None with { OwnLaunchesGone = [place.Id] };
        if (program == chosen) return LibraryChange.None;
        // Arguments belong to the program they were found for.
        return LibraryChange.None with { Launches = [new(place.Id, LaunchOrigin.User, new(program, []))] };
    }

    // Other becomes a part of game. Always between games that stand for themselves, so there is never a circle.
    public static LibraryChange Join(LibrarySnapshot library, string game, string other)
    {
        var resolve = library.Resolver();
        (game, other) = (resolve(game), resolve(other));
        if (game == other || !Exists(game) || !Exists(other)) return LibraryChange.None;
        // What the player says last counts.
        var gone = library.Apart.Length == 0 ? [] : Between(library.Installations.Where(i => resolve(i.GameId) == game), library.Installations.Where(i => resolve(i.GameId) == other)).ToHashSet();
        // And what was said about a place that nobody has any more: the game has moved since, and would be two again back in its old folder.
        var (mine, all) = (library.Apart.Length == 0 ? [] : library.Installations.Where(i => resolve(i.GameId) is var id && (id == game || id == other)).Select(Name).ToHashSet(), library.Apart.Length == 0 ? [] : library.Installations.Select(Name).ToHashSet());
        return LibraryChange.None with { Aliases = [new(other, game)], ApartGone = [.. library.Apart.Where(pair => gone.Contains(pair) || mine.Contains(pair.One) && !all.Contains(pair.Other) || mine.Contains(pair.Other) && !all.Contains(pair.One))] };

        bool Exists(string id) => library.Games.Any(g => g.Id == id);
    }

    // It is remembered place by place, so that no search joins them again.
    public static LibraryChange Separate(LibrarySnapshot library, string old)
    {
        if (library.Aliases.All(a => a.OldId != old)) return LibraryChange.None;
        var (before, after) = (library.Resolver(), (library with { Aliases = [.. library.Aliases.Where(a => a.OldId != old)] }).Resolver());
        var both = library.Installations.Where(i => before(i.GameId) == before(old)).ToLookup(i => after(i.GameId) == old);
        return LibraryChange.None with { AliasesGone = [old], Apart = [.. Between(both[true], both[false]).Except(library.Apart)] };
    }

    // Two games of one name that never were one. No search joins them, and nobody asks again.
    public static LibraryChange Differ(LibrarySnapshot library, string one, string other)
    {
        var resolve = library.Resolver();
        (one, other) = (resolve(one), resolve(other));
        return one == other ? LibraryChange.None
            : LibraryChange.None with { Apart = [.. Between(library.Installations.Where(i => resolve(i.GameId) == one), library.Installations.Where(i => resolve(i.GameId) == other)).Except(library.Apart)] };
    }

    private static IEnumerable<ApartPair> Between(IEnumerable<StoredInstallation> here, IEnumerable<StoredInstallation> there)
    {
        // A place that another one took over is only a sign to that one.
        var others = there.Where(Stands).Select(Name).ToArray();
        return here.Where(Stands).SelectMany(_ => others, (one, other) => ApartPair.Of(Name(one), other)).OfType<ApartPair>().Distinct();

        static bool Stands(StoredInstallation i) => i.Source == LibrarySources.File || !(i.SourceKey.StartsWith(LibrarySnapshot.Moved, StringComparison.Ordinal) && i.SourceKey.Contains('>'));
    }

    private static (string, string) Name(StoredInstallation i) => ApartPair.Name(i.Source, i.SourceKey);

    // An option of one game. Null or nothing takes it back, so the normal state stands nowhere.
    public static LibraryChange Option(LibrarySnapshot library, string game, string name, string? value)
    {
        string id = library.Resolver()(game);
        var now = library.Options.FirstOrDefault(o => o.GameId == id && o.Name == name);
        if (string.IsNullOrWhiteSpace(value)) return now == null ? LibraryChange.None : LibraryChange.None with { OptionsGone = [now.Key] };
        return now?.Value == value || library.Games.All(g => g.Id != id) ? LibraryChange.None : LibraryChange.None with { Options = [new(id, name, value)] };
    }

    // The answer of the player about a database. The game can have been joined meanwhile: then it is for the one that is there now,
    // unless that one has an answer of its own, which was given for another title or console.
    public static LibraryChange Answer(LibrarySnapshot library, DatabaseChoice choice)
    {
        var (asked, id) = (choice.GameId, library.Resolver()(choice.GameId));
        choice = choice with { GameId = id };
        bool other = id != asked && library.Choices.Any(c => c.Key == choice.Key && !(NameRules.SameTitle(c.Asked, choice.Asked) && NameRules.SameConsole(c.Console, choice.Console)));
        return !other && library.Games.Any(g => g.Id == id) ? LibraryChange.None with { Choices = [choice] } : LibraryChange.None;
    }

    // Takes an answer back, and only this one: Entry is what was answered, null for "None of these", and Asked the title it was for.
    public static LibraryChange Unanswer(LibrarySnapshot library, ChoiceKey key, string? entry, string asked)
    {
        key = key with { GameId = library.Resolver()(key.GameId) };
        return library.Choices.Any(c => c.Key == key && c.Entry == entry && NameRules.SameTitle(c.Asked, asked)) ? LibraryChange.None with { ChoicesGone = [key] } : LibraryChange.None;
    }

    private static LibraryChange Game(LibrarySnapshot library, string id, Func<StoredGame, StoredGame> edit)
    {
        id = library.Resolver()(id);
        if (library.Games.FirstOrDefault(g => g.Id == id) is not { } old) return LibraryChange.None;
        var next = edit(old);
        return next == old ? LibraryChange.None : LibraryChange.None with { Games = [next] };
    }
}
