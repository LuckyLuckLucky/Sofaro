using Sofaro.Core;

namespace Sofaro.Application;

/// <summary>A launcher and the search of the folders find the same game, each for itself. After a round of searches this looks at the whole
/// library and joins what lies in one folder now. Pure, and a second time gives no change.</summary>
/// <remarks>In doubt two games stay two. Joined by mistake they would mix their hours and saves, left apart by mistake the player joins them
/// with one press. A join can be taken back, and what the player has separated is never joined here.
/// The place of a launcher remembers as its mark which files it meant when it was joined. When the launcher has another id in that folder
/// later, the mark tells whether it is the same game under a new id or another game.
/// Only what was seen in this very round counts. A row from before can speak of a game that is long gone from the folder, and the launcher
/// has put another one there since.</remarks>
public static class FolderJoins
{
    // Local is what the search of the folders has just found. Named are the games that the launchers asked before it in the same round really had
    // in their lists, by LibrarySources.Same: a list that could be read only in part says nothing about the others.
    public static LibraryChange Step(LibrarySnapshot library, SourceResult local, IReadOnlySet<(string Source, string Key)> named, DateOnly today, Func<string> newId)
    {
        var seen = local.Games.Where(game => game is { Source: LibrarySources.Local, State: InstallState.Ready }).Select(game => LibrarySources.Same(game.Source, game.SourceKey)).ToHashSet(StringComparer.Ordinal);
        List<IGrouping<string, StoredInstallation>> folders = [.. library.Installations.Where(i => LibrarySources.IsStore(i.Source) && i.Folder.Length > 0 && i.State is InstallState.Ready or InstallState.Partial)
            .GroupBy(i => Plain(i.Folder), StringComparer.Ordinal).OrderBy(folder => folder.Key, StringComparer.Ordinal)];
        if (folders.Count == 0) return LibraryChange.None;
        var lying = library.Installations.Where(i => i is { Source: LibrarySources.Local, State: InstallState.Ready, Mark: not null } && seen.Contains(LibrarySources.Same(i.Source, i.SourceKey)))
            .ToLookup(i => Plain(i.Folder), StringComparer.Ordinal);
        // One folder can stand there twice, written in another case. Then nobody knows which one counts.
        folders.RemoveAll(folder => lying[folder.Key].Take(2).Count() != 1 || !folder.All(i => named.Contains(ApartPair.Name(i.Source, i.SourceKey))));
        var all = LibraryChange.None;
        var now = library;
        // Folders with other games have nothing to do with each other, so they are decided together. One with a game that has just changed comes
        // in the next round, or a library with thousands of new games would be built anew for each of them.
        while (folders.Count > 0)
        {
            var view = new View(now);
            HashSet<string> touched = new(StringComparer.Ordinal);
            List<LibraryChange> news = [];
            List<IGrouping<string, StoredInstallation>> later = [];
            foreach (var folder in folders)
            {
                var place = lying[folder.Key].Single();
                string[] games = [view.GameOf(place), .. folder.Select(view.GameOf)];
                if (games.Any(touched.Contains))
                {
                    later.Add(folder);
                    continue;
                }
                var change = Folder(view, place, [.. folder.OrderBy(i => i.Source, StringComparer.Ordinal).ThenBy(i => i.SourceKey, StringComparer.Ordinal)], today, newId);
                if (change.IsEmpty) continue;
                news.Add(change);
                touched.UnionWith(games);
            }
            if (news.Count == 0) break;
            var step = LibraryChange.Together([.. news]);
            now = now.With(step);
            all = LibraryChange.Together([all, step]);
            folders = later;
        }
        // Every row once, as it is at the end.
        var (changed, places) = (all.Games.Select(g => g.Id).ToHashSet(StringComparer.Ordinal), all.Installations.Select(i => i.Id).ToHashSet(StringComparer.Ordinal));
        return all with { Games = [.. now.Games.Where(g => changed.Contains(g.Id))], Installations = [.. now.Installations.Where(i => places.Contains(i.Id))] };
    }

    private static string Plain(string folder) => LibraryPlaces.Plain(folder).ToUpperInvariant();

    // The library as it stands, looked up once for all folders.
    private sealed class View(LibrarySnapshot library)
    {
        private readonly Func<string, string> resolve = library.Resolver();
        private ILookup<string, StoredInstallation>? places, gone;
        private Dictionary<string, StoredGame>? games;

        public LibrarySnapshot Library => library;
        public string GameOf(StoredInstallation place) => resolve(place.GameId);
        public StoredInstallation[] Of(string game) => [.. (places ??= library.Installations.ToLookup(GameOf, StringComparer.Ordinal))[game]];
        public Dictionary<string, StoredGame> Games => games ??= library.Games.ToDictionary(g => g.Id, StringComparer.Ordinal);
        // The places of launchers that once were in this folder.
        public IEnumerable<StoredInstallation> Gone(string folder) => (gone ??= library.Installations.Where(i => LibrarySources.IsStore(i.Source) && i.State == InstallState.Missing && i.Folder.Length > 0)
            .ToLookup(i => Plain(i.Folder), StringComparer.Ordinal))[Plain(folder)];

        public bool Separated(StoredInstallation[] here, StoredInstallation[] there)
        {
            if (library.Apart.Length == 0) return false;
            var (one, two) = (Names(here), Names(there));
            return library.Apart.Any(pair => one.Contains(pair.One) && two.Contains(pair.Other) || two.Contains(pair.One) && one.Contains(pair.Other));

            static HashSet<(string, string)> Names(StoredInstallation[] all) => [.. all.Select(i => ApartPair.Name(i.Source, i.SourceKey))];
        }
    }

    private static LibraryChange Folder(View view, StoredInstallation local, StoredInstallation[] stores, DateOnly today, Func<string> newId)
    {
        var mine = view.GameOf(local);
        // One already. An update has changed the files, and it is still that game. What lies beside it, an extra, was there with these files too.
        if (stores.Any(i => view.GameOf(i) == mine))
            return LibraryChange.None with { Installations = [.. stores.Where(i => i.Mark != local.Mark).Select(i => i with { Mark = local.Mark })] };
        // A game and its extra, or two launchers: nobody says which one the search has found.
        if (stores is not [var store]) return LibraryChange.None;
        var other = view.GameOf(store);
        var (here, there) = (view.Of(mine), view.Of(other));
        if (view.Separated(here, there)) return LibraryChange.None;
        // The same files had another id in this launcher, and the player has separated the folder from that one. The new id changes nothing about it.
        StoredInstallation[] before = [.. view.Gone(local.Folder).Where(i => i.Source == store.Source && i.Mark == local.Mark)];
        if (before.Length > 0 && view.Separated([local], before)) return LibraryChange.None;
        // Other games of a launcher that this one was.
        var rivals = here.Where(i => LibrarySources.IsStore(i.Source) && there.Any(one => one.Source == i.Source && one.SourceKey != i.SourceKey)).ToArray();
        if (rivals.Length == 0)
        {
            // It belongs to a game that another launcher names otherwise, and its files were others then: that game is gone from here, or it lies
            // somewhere else by now. With the same name it is one game out of two launchers.
            StoredInstallation[] others = [.. here.Where(i => LibrarySources.IsStore(i.Source) && i.Source != store.Source && NameKey.Of(i.Title) != NameKey.Of(store.Title))];
            if (others.Length == 0 || others.Any(i => i.Mark == local.Mark)) return Join(view, view.Games[mine], store with { Mark = local.Mark });
            return others.All(i => i.Mark != null && (i.State == InstallState.Missing) == Same(i.Folder, local.Folder)) ? Split(view, local, others[0].Mark!, store, today, newId) : LibraryChange.None;
        }
        // Only what the launcher had in this very folder, and has no more, can have become the new one.
        if (rivals.Any(i => i.Source != store.Source || i.State != InstallState.Missing || i.Mark == null || !Same(i.Folder, local.Folder))) return LibraryChange.None;
        if (rivals.Any(i => i.Mark == local.Mark))
            // The same files under a new id. One that lay beside it before is an extra.
            return store.Mark == null ? Join(view, view.Games[mine], store with { Mark = local.Mark }) : LibraryChange.None;
        return Split(view, local, rivals[0].Mark!, store, today, newId);
    }

    private static bool Same(string a, string b) => LibraryPlaces.Plain(a).Equals(LibraryPlaces.Plain(b), StringComparison.OrdinalIgnoreCase);

    // Always into the game of the launcher: it knows the title and stays when the folder changes. Hours, backups and covers follow the old id.
    // What the player set for either one holds for both.
    private static LibraryChange Join(View view, StoredGame from, StoredInstallation store)
    {
        var to = view.Games[view.GameOf(store)];
        var next = to with { UserTitle = to.UserTitle ?? from.UserTitle, Hidden = to.Hidden || from.Hidden, UserInstallation = to.UserInstallation ?? from.UserInstallation };
        var set = view.Library.Options.Where(o => o.GameId == to.Id).Select(o => o.Name).ToHashSet(StringComparer.Ordinal);
        var answers = view.Library.Choices;
        var answered = answers.Where(c => c.GameId == to.Id).Select(c => c.Source).ToHashSet(StringComparer.Ordinal);
        return LibraryChange.None with
        {
            Games = next == to ? [] : [next], Installations = [store], Aliases = [new(from.Id, to.Id)],
            Choices = [.. answers.Where(c => c.GameId == from.Id && !answered.Contains(c.Source)).Select(c => c with { GameId = to.Id })],
            Options = [.. view.Library.Options.Where(o => o.GameId == from.Id && !set.Contains(o.Name)).Select(o => o with { GameId = to.Id })]
        };
    }

    // Another game lies in the folder now. The old one keeps its row, its hours and what the player set, as a game that is gone, and comes back
    // when its files are found somewhere else. What lies there now is new.
    private static LibraryChange Split(View view, StoredInstallation local, string before, StoredInstallation store, DateOnly today, Func<string> newId)
    {
        var id = GameIds.Of(local.Source, local.SourceKey, local.Mark).FirstOrDefault(id => !view.Games.ContainsKey(id)) ?? newId();
        var game = new StoredGame(id, local.Title, today);
        var fresh = new StoredInstallation(newId(), id, local.Source, local.SourceKey, local.Title, local.Folder, local.State, today, local.Console, local.Mark);
        return LibraryChange.Together([LibraryChange.None with
        {
            Games = [game],
            Installations = [local with { State = InstallState.Missing, SourceKey = LibrarySnapshot.Moved + local.Id, Mark = before }, fresh],
            Launches = [.. view.Library.Launches.Where(l => l.InstallationId == local.Id && l.Origin == LaunchOrigin.Import).Select(l => l with { InstallationId = fresh.Id })]
        }, Join(view, game, store with { Mark = local.Mark })]);
    }
}
