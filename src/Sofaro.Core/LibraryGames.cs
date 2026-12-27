namespace Sofaro.Core;

public static class LibraryGames
{
    // Each hidden game once. One that was joined into another is no game of its own.
    public static (string Id, string Title)[] Hidden(LibrarySnapshot library)
    {
        var resolve = library.Resolver();
        return [.. library.Games.Where(g => g.Hidden && resolve(g.Id) == g.Id).Select(g => (g.Id, g.Shown)).OrderBy(g => g.Shown, StringComparer.CurrentCultureIgnoreCase)];
    }

    // The title of a running game that is not the selected one, for example because it was hidden or uninstalled while
    // Sofaro was closed. Null: nothing runs, or the list shows the right game. Empty: nobody knows its title any more.
    public static string? RunningApart(LibrarySnapshot library, GameList list, string? running)
    {
        if (running == null) return null;
        var id = library.Resolver()(running);
        return list.Count > 0 && list.Current.Id == id ? null : library.Games.FirstOrDefault(g => g.Id == id)?.Shown ?? WebApps.Of(id)?.Name ?? "";
    }

    // The games of which something is still there: ready, half loaded, on a drive that is away, or hidden by the player.
    public static HashSet<string> Here(LibrarySnapshot library)
    {
        var game = library.Resolver();
        return library.Installations.Where(place => place.State != InstallState.Missing).Select(place => game(place.GameId)).ToHashSet(StringComparer.Ordinal);
    }

    // What home and the shelf show: every game once, with the installation that starts. Uninstalled games stay
    // in the library but not in the list. Games on a missing drive are shown, their start says what is wrong.
    public static Game[] Shown(LibrarySnapshot library)
    {
        var game = library.Resolver();
        var places = new LibraryPlaces(library);
        var installed = library.Installations.Where(places.Counts).ToLookup(i => game(i.GameId), StringComparer.Ordinal);
        List<Game> shown = [];
        foreach (var entry in library.Games)
        {
            if (entry.Hidden || game(entry.Id) != entry.Id) continue;
            if (Best(places, installed[entry.Id], entry) is not { } best) continue;
            var launch = places.Launch(best) ?? new("", []);
            var shelf = places.Shelf(best);
            shown.Add(new(entry.Id, launch.Program, launch.Arguments, places.Folder(best), launch.ProcessName, launch.ViaLauncher, launch.Exclude,
                Title: entry.Shown, Console: shelf, Genre: entry.Genre) { Offline = best.State == InstallState.Offline, Original = shelf == PriorGame.Recompilation && places.Console(best) is var from && from != shelf ? from : null });
        }
        return [.. shown];
    }

    // The consoles on which this one entry can start, when the player has joined several. The one that starts now is the first. Empty for nearly every game.
    public static (string Installation, string Console)[] Versions(LibrarySnapshot library, string id)
    {
        var game = library.Resolver();
        if (library.Games.FirstOrDefault(g => g.Id == game(id)) is not { } entry) return [];
        var places = new LibraryPlaces(library);
        var all = places.InOrder(library.Installations.Where(i => places.Counts(i) && game(i.GameId) == entry.Id && (places.Launch(i) != null || i.Source == LibrarySources.Emulated)), entry.UserInstallation)
            .Select(i => (i.Id, Console: Consoles.Shown(places.Shelf(i) ?? Consoles.Pc))).DistinctBy(one => one.Console).ToArray();
        return all.Length > 1 ? all : [];
    }

    // The emulated installation that Shown starts only with what the search worked out. Null for every other game.
    public static StoredInstallation? Emulated(LibrarySnapshot library, string id)
    {
        var game = library.Resolver();
        if (library.Games.FirstOrDefault(g => g.Id == game(id)) is not { } entry) return null;
        var places = new LibraryPlaces(library);
        return Best(places, library.Installations.Where(i => places.Counts(i) && game(i.GameId) == entry.Id), entry) is { Source: LibrarySources.Emulated } best &&
            places.Guessed(best) ? best : null;
    }

    // An emulated game without an emulator is shown too: the way to its emulator is told when it is started.
    private static StoredInstallation? Best(LibraryPlaces places, IEnumerable<StoredInstallation> installed, StoredGame game) =>
        places.InOrder(installed, game.UserInstallation).FirstOrDefault(i => places.Launch(i) != null || i.Source == LibrarySources.Emulated);
}
