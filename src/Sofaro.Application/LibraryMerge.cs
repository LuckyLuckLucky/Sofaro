using Sofaro.Core;

namespace Sofaro.Application;

// Compares what a source found with what is stored. Pure: the same input gives the same change, and a second
// run without news gives none. It never names anything the player set, and it never removes anything.
public static class LibraryMerge
{
    public static LibraryChange Merge(LibrarySnapshot stored, SourceResult result, DateOnly today, Func<string> newId, EarlierMarks? earlier = null)
    {
        // Once taken over, games.json has nothing to say any more.
        if (result.Source == LibrarySources.File && stored.FileTaken) return LibraryChange.None;
        var games = stored.Games.ToDictionary(g => g.Id);
        var own = stored.Installations.Where(i => i.Source == result.Source).ToArray();
        var keys = LibrarySources.HasPaths(result.Source) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var launches = stored.Launches.Where(l => l.Origin == LaunchOrigin.Import).ToDictionary(l => l.InstallationId, l => l.Launch);
        var chosen = stored.Launches.Where(l => l.Origin == LaunchOrigin.User).ToDictionary(l => l.InstallationId, l => l.Launch);
        var found = result.Games.Where(g => g.Source == result.Source).DistinctBy(g => g.SourceKey, keys).ToArray();
        var foundKeys = found.Select(g => g.SourceKey).ToHashSet(keys);
        var at = found.ToDictionary(g => g.SourceKey, keys);
        // One folder can stand there twice, written in another case. What lies in it now counts.
        var known = own.GroupBy(i => i.SourceKey, keys).ToDictionary(same => same.Key, same => same.OrderByDescending(i => i.Mark != null && i.Mark == at.GetValueOrDefault(same.Key)?.Mark)
            .ThenBy(i => i.State).ThenByDescending(i => i.LastSeen).ThenBy(i => i.Id, StringComparer.Ordinal).First(), keys);

        // Another game lies in its folder now, and its own mark is found in exactly one place: it has left. A copy that was made before
        // an update has the old mark too, but then the folder still holds a game of this title, and nothing moved.
        var (withMark, storedMark) = (found.Where(g => g.Mark != null).ToLookup(g => g.Mark!), own.Where(i => i.Mark != null).ToLookup(i => i.Mark!));
        StoredInstallation[] lying = [.. own.Where(i => at.GetValueOrDefault(i.SourceKey) is { State: InstallState.Ready or InstallState.Partial, Title.Length: > 0 })];
        var left = lying.Where(i => i.Mark != null && at[i.SourceKey] is var now &&
            now.Mark != i.Mark && now.Title != i.Title && withMark[i.Mark].Count() == 1 && storedMark[i.Mark].Count() == 1).Select(i => i.Id).ToHashSet();
        var pushedOut = lying.Where(i => known[i.SourceKey].Id != i.Id).ToList();
        foreach (var i in lying.Where(i => left.Contains(i.Id) && known.GetValueOrDefault(i.SourceKey)?.Id == i.Id)) known.Remove(i.SourceKey);
        // A game that is known from somewhere else lies in the folder of another one now, moved or copied, also when only half a search
        // says so. Nothing of the old one is for it. A game nobody knows can be a new version under another name, so it keeps the row.
        // Half a search gives a row without a mark to a game that may have moved. One that was only half copied has none either.
        pushedOut.AddRange([.. found.Select(g => (Game: g, Old: known.GetValueOrDefault(g.SourceKey)))
            .Where(pair => pair.Old is { } old && (old.Mark != null || old.State != InstallState.Partial) && old.Mark != pair.Game.Mark && old.Title != pair.Game.Title && pair.Game.Mark != null && storedMark[pair.Game.Mark].Any(i => i.Id != old.Id)).Select(pair => pair.Old!)]);
        // The same when a launcher has another game there: with another program and another name it is not a new version of the old one. Or when the
        // game is one of a launcher, and that one has it here no more. What the player has separated from the launcher was never its game.
        if (result.Source == LibrarySources.Local && stored.Installations.Where(i => LibrarySources.IsStore(i.Source) && i.Folder.Length > 0).ToArray() is { Length: > 0 } stores)
        {
            var (inFolder, whose) = (stores.Where(i => i.State != InstallState.Missing).ToLookup(i => LibraryPlaces.Plain(i.Folder), StringComparer.OrdinalIgnoreCase), stored.Resolver());
            var ofStore = stores.Select(i => whose(i.GameId)).ToHashSet(StringComparer.Ordinal);
            bool Apart(StoredInstallation one, StoredInstallation two) => stored.Apart.Length > 0 && ApartPair.Of(NameOf(one), NameOf(two)) is { } pair && stored.Apart.Contains(pair);
            pushedOut.AddRange([.. lying.Where(i => known.GetValueOrDefault(i.SourceKey)?.Id == i.Id && i.Mark != null && at[i.SourceKey] is { State: InstallState.Ready, Mark: { } mark } now && mark != i.Mark && now.Title != i.Title &&
                inFolder[LibraryPlaces.Plain(now.Folder)].ToArray() is var there && (there.Length > 0 || ofStore.Contains(whose(i.GameId))) && there.All(one => whose(one.GameId) != whose(i.GameId) && !Apart(i, one)))]);
        }
        foreach (var i in pushedOut.Where(i => known.GetValueOrDefault(i.SourceKey)?.Id == i.Id)) known.Remove(i.SourceKey);

        var changedGames = new Dictionary<string, StoredGame>();
        var changedInstallations = new Dictionary<string, StoredInstallation>();
        List<StoredLaunch> changedLaunches = [];
        List<StoreEntry> newEntries = [];
        List<GameAlias> joins = [];
        var before = stored.Resolver();
        // Joins of this run count at once. Two moves in one search could otherwise join two games into each other.
        var joined = new Dictionary<string, string>(StringComparer.Ordinal);
        // For thousands of new games at once: which installation starts something, and which one lies in a folder.
        var starters = new Lazy<ILookup<string, StoredInstallation>>(() =>
        {
            var by = stored.Installations.ToDictionary(i => i.Id);
            return stored.Launches.Select(l => (App: SteamApp(l.Launch), Place: by[l.InstallationId])).Where(pair => pair.App != null).Distinct().ToLookup(pair => pair.App!, pair => pair.Place);
        });
        // Which installation opens a file, for emulated games.
        var openers = new Lazy<ILookup<string, StoredInstallation>>(() =>
        {
            var by = stored.Installations.ToDictionary(i => i.Id);
            return stored.Launches.SelectMany(l => l.Launch.Arguments.Distinct(StringComparer.OrdinalIgnoreCase), (l, a) => (Argument: a, Place: by[l.InstallationId]))
                .Distinct().ToLookup(pair => pair.Argument, pair => pair.Place, StringComparer.OrdinalIgnoreCase);
        });
        // An entry that gave way still names its old folder, and a missing place was there once. Another game can be there now.
        // Emulated games share their folder, so it proves nothing about them.
        var standing = new LibraryPlaces(stored);
        var places = new Lazy<ILookup<string, StoredInstallation>>(() => stored.Installations
            .Where(i => i.Folder.Length > 0 && i.State != InstallState.Missing && i.Source != LibrarySources.Emulated && !LibrarySources.IsStore(i.Source) && !standing.HasPlace(i))
            .ToLookup(i => LibraryPlaces.Plain(i.Folder), StringComparer.OrdinalIgnoreCase));

        var inSteam = new Lazy<ILookup<string, StoredInstallation>>(() => stored.Installations.Where(i => i.Source == LibrarySources.Steam).ToLookup(i => i.SourceKey));
        var entered = stored.Entries.Where(e => e.Store == result.Source).ToDictionary(e => e.StoreId);
        // Folders in which this source has several games: found now, or stored and neither found nor gone.
        var shared = new Lazy<HashSet<string>>(() => found.Where(g => g.State != InstallState.Missing).Select(g => g.Title.Length > 0 ? g.Folder : known.GetValueOrDefault(g.SourceKey)?.Folder ?? "")
            .Concat(own.Where(i => !result.Complete && i.State != InstallState.Missing && !foundKeys.Contains(i.SourceKey)).Select(i => i.Folder))
            .Where(folder => folder.Length > 0).GroupBy(LibraryPlaces.Plain, StringComparer.OrdinalIgnoreCase).Where(same => same.Skip(1).Any()).Select(same => same.Key).ToHashSet(StringComparer.OrdinalIgnoreCase));
        // What the player has separated: for a place the others, and the installations that stand under a name now.
        var pairs = new Lazy<ILookup<(string, string), (string, string)>>(() => stored.Apart.SelectMany(pair => new[] { (pair.One, pair.Other), (One: pair.Other, Other: pair.One) }).ToLookup(pair => pair.One, pair => pair.Other));
        var named = new Lazy<ILookup<(string, string), StoredInstallation>>(() => stored.Installations.ToLookup(NameOf));
        List<ApartPair> newPairs = [];
        List<StoredOption> newOptions = [];
        // How many entries mean the same game: those of this run, and stored ones that it does not name.
        var meant = new Lazy<Dictionary<string, int>>(() => found.Select(g => Existing(g)?.Game).OfType<string>()
            .Concat(own.Where(i => i.State != InstallState.Missing && !foundKeys.Contains(i.SourceKey)).Select(i => resolve(i.GameId)))
            .GroupBy(id => id).ToDictionary(same => same.Key, same => same.Count()));

        foreach (var game in found)
        {
            // A source can know that a game exists and nothing else, for example while its drive is missing.
            bool stateOnly = game.Title.Length == 0;
            // Half a search proves no game missing, also not one that it names.
            if (game.State == InstallState.Missing && !result.Complete && !result.Facts) continue;
            if ((known.GetValueOrDefault(game.SourceKey) ?? Moved(game)) is { } old)
            {
                // A deleted game is being copied into its folder again. It is back when it is whole.
                if (game.State == InstallState.Partial && old is { State: InstallState.Missing, Mark: not null, Source: LibrarySources.Local }) continue;
                // Still being copied, so nobody can say which game it is. The title is needed to tell that later.
                if (!stateOnly && game.State == InstallState.Partial && old.Mark != null && old.Title != game.Title && old.Source == LibrarySources.Local) stateOnly = true;
                // A program holds one of its large files. That is no reason for a whole game to leave the shelf.
                // Its title can be another one only because of its neighbours. The same program says that it is still that game.
                bool stays = game is { State: InstallState.Partial, Held: true } && old is { State: not InstallState.Missing, Mark: not null } &&
                    (old.Title == game.Title || game.Launch != null && launches.GetValueOrDefault(old.Id)?.Program.Equals(game.Launch.Program, StringComparison.OrdinalIgnoreCase) == true);
                if (stays) stateOnly = false;
                var state = stays ? InstallState.Ready : game.State;
                Update(old, stateOnly ? old with { State = game.State } : old with
                {
                    SourceKey = game.SourceKey, Title = game.Title, Folder = game.Folder, State = state,
                    Console = game.Console ?? old.Console, Mark = MayBeMoved(game) ? old.Mark : game.Mark ?? old.Mark
                });
                if (stateOnly) continue;
                // Its entry came while the game was gone. Now the entry gives way to it, as it would have done then.
                if (old is { State: InstallState.Missing, StandsFor: null, Source: LibrarySources.Steam } && game.State is (InstallState.Ready or InstallState.Partial) &&
                    starters.Value[game.SourceKey].Where(i => i.Source == LibrarySources.File && resolve(i.GameId) == resolve(old.GameId))
                        .OrderBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault() is { } waiting)
                    changedInstallations[old.Id] = changedInstallations.GetValueOrDefault(old.Id, old) with { StandsFor = waiting.Id };
                // Its mark is new, so only now it is known whose copy it is.
                if (old.Mark == null) Inherit(game);
                // First seen while it was still being copied. Now its mark tells that it is a game from another folder.
                if (old.Mark != game.Mark && Moved(game) is { } from && from.Id != old.Id && !Rivals(resolve(old.GameId), resolve(from.GameId)) && !AreApart(resolve(old.GameId), resolve(from.GameId)))
                {
                    // Another source can have named the new folder first. Then both are one game already.
                    var given = Now(resolve(old.GameId));
                    Join(old.GameId, from.GameId);
                    TakeOver(from, old, given);
                }
                else if (old.Folder != game.Folder) Relocate(old.Id, old.Folder, old.Id, game.Folder);
                Describe(old, game);
                Start(old.Id, game.Launch);
            }
            else if (!stateOnly && game.State is InstallState.Ready or InstallState.Partial) Add(game);
        }
        // Their folder is taken. When the game is found again, its mark tells.
        foreach (var old in pushedOut)
            if (!changedInstallations.ContainsKey(old.Id))
                changedInstallations[old.Id] = old with { State = InstallState.Missing, SourceKey = LibrarySnapshot.Moved + old.Id, Mark = old.Mark == at[old.SourceKey].Mark ? null : old.Mark };
        if (result.Complete && result.Source != LibrarySources.File)
            foreach (var old in own)
                if (!foundKeys.Contains(old.SourceKey) && !changedInstallations.ContainsKey(old.Id))
                    Update(old, old with { State = InstallState.Missing });
        return Followed(stored, new([.. changedGames.Values], [.. changedInstallations.Values], [.. changedLaunches], [.. newEntries], [.. joins], [])
        { TakesFile = result.Source == LibrarySources.File && result.Complete, Apart = [.. newPairs.Distinct().Except(stored.Apart)], Options = [.. newOptions] });

        string resolve(string id)
        {
            for (id = before(id); joined.TryGetValue(id, out var next);) id = before(next);
            return id;
        }

        StoredGame Now(string id) => changedGames.GetValueOrDefault(id) ?? games[id];

        // Only a game that stands for itself is joined, and never into itself.
        void Join(string game, string into)
        {
            game = resolve(game);
            if (resolve(into) == game) return;
            joins.Add(new(game, into));
            joined[game] = into;
            if (meant.IsValueCreated && meant.Value.Remove(game, out int count)) meant.Value[resolve(into)] = meant.Value.GetValueOrDefault(resolve(into)) + count;
        }

        // Half a search found it, and a game with the same mark was not seen: moved or a copy, nobody knows yet.
        // Without the mark the next whole search still can tell.
        bool MayBeMoved(FoundGame news) => !result.Complete && news.Mark != null &&
            storedMark[news.Mark].Concat(Earlier(news)).Any(i => i.State != InstallState.Missing && !foundKeys.Contains(i.SourceKey));

        void Update(StoredInstallation old, StoredInstallation next)
        {
            // One that is missing for sure stays missing until it is found, also when its drive goes away later.
            if (old.State == InstallState.Missing && next.State == InstallState.Offline) next = next with { State = InstallState.Missing };
            if (next.State is InstallState.Ready or InstallState.Partial) next = next with { LastSeen = today };
            if (next != old) changedInstallations[old.Id] = next;
        }

        // The imported title follows the store. A title the player set lies beside it.
        void Describe(StoredInstallation old, FoundGame news)
        {
            var game = Now(old.GameId);
            var after = game with { Title = news.Title, Genre = news.Genre ?? game.Genre };
            if (after != game) changedGames[after.Id] = after;
        }

        // What the player set for an installation belongs to the place the game has now. The old place loses its mark,
        // or the next move would find two games that disappeared.
        void TakeOver(StoredInstallation from, StoredInstallation to, StoredGame given)
        {
            var next = changedInstallations.GetValueOrDefault(to.Id) ?? to;
            changedInstallations[to.Id] = next with
            {
                UserConsole = next.UserConsole ?? from.UserConsole, StandsFor = next.StandsFor ?? from.StandsFor, Hidden = next.Hidden || from.Hidden
            };
            // Another game can come to the old place, and it is not this one.
            changedInstallations[from.Id] = @from with { State = InstallState.Missing, Mark = null, SourceKey = $"{LibrarySnapshot.Moved}{from.Id}>{to.Id}",
                // It would go on covering its entry, also after the player has separated the two.
                StandsFor = next.StandsFor == null || next.StandsFor == from.StandsFor ? null : from.StandsFor };
            Relocate(from.Id, from.Folder, to.Id, next.Folder);
            var game = Now(resolve(from.GameId));
            if (given.Id != game.Id) newOptions.AddRange(stored.Options.Where(o => o.GameId == given.Id).Select(o => o with { GameId = game.Id }));
            // What the player did with it in its new place counts too, and first: that is what they saw last.
            var after = game with { UserInstallation = given.UserInstallation ?? (game.UserInstallation == from.Id ? to.Id : game.UserInstallation), UserTitle = given.UserTitle ?? game.UserTitle, Hidden = game.Hidden || given.Hidden };
            if (after != game) changedGames[game.Id] = after;
        }

        // The program the player chose moves with the folder.
        void Relocate(string from, string old, string to, string now)
        {
            if (chosen.GetValueOrDefault(from) is not { } own || from != to && chosen.ContainsKey(to)) return;
            var moved = LibraryPlaces.Moved(own, old, now);
            if (from != to || !Same(own, moved)) changedLaunches.Add(new(to, LaunchOrigin.User, moved));
        }

        void Start(string installation, FoundLaunch? launch)
        {
            if (launch != null && !Same(launches.GetValueOrDefault(installation), launch))
                changedLaunches.Add(new(installation, LaunchOrigin.Import, launch));
        }

        // Places that had exactly these files earlier while Sofaro was open. When a game goes to another drive file by file, a search in the middle
        // marks what is left of it, and only the mark from before says which game it was. The files of a kit are the same in many games as long as
        // they are half copied, so the name has to be the same too, and the game was there until now.
        IEnumerable<StoredInstallation> Earlier(FoundGame news) => earlier == null || news.Mark == null || news.Source != LibrarySources.Local ? []
            : own.Where(i => i.Mark != null && i.Title == news.Title && i.LastSeen >= today.AddDays(-1) && earlier.Had(i.Id, news.Mark));

        // A renamed or moved folder: exactly one game disappeared and exactly one new one has its mark.
        // The new one can be known already, from the time when it was still being copied and had no mark.
        StoredInstallation? Moved(FoundGame news)
        {
            if (news.Mark == null || news.State != InstallState.Ready) return null;
            bool IsGone(StoredInstallation i) => left.Contains(i.Id) || !foundKeys.Contains(i.SourceKey) && (result.Complete || i.State == InstallState.Missing);
            var gone = Earlier(news).Where(IsGone).Take(2).ToArray();
            if (gone.Length == 0) gone = storedMark[news.Mark].Where(IsGone).Take(2).ToArray();
            if (gone.Length != 1 || withMark[news.Mark].Count(g => known.GetValueOrDefault(g.SourceKey)?.Mark != news.Mark) != 1) return null;
            // A game that is known and only looks different now has to have the name as well. What is left of two games of one kit is the same.
            return known.GetValueOrDefault(news.SourceKey)?.Mark != null && gone[0].Title != news.Title ? null : gone[0];
        }

        void Add(FoundGame news)
        {
            // Games from games.json keep their id, so covers and history still fit.
            var id = news.Source == LibrarySources.File ? news.SourceKey
                : GameIds.Of(news.Source, news.SourceKey, news.Mark).FirstOrDefault(id => !games.ContainsKey(id) && !changedGames.ContainsKey(id)) ?? newId();
            if (!games.ContainsKey(id)) changedGames[id] = new(id, news.Title, today, news.Genre);
            // Joined, not mixed: undoing it is one row.
            var installation = new StoredInstallation(newId(), id, news.Source, news.SourceKey, news.Title, news.Folder,
                news.State, today, news.Console, MayBeMoved(news) ? null : news.Mark);
            Start(installation.Id, news.Launch);
            Inherit(news);
            if (news.Source == LibrarySources.File) installation = Meet(installation, news);
            else if (Existing(news) is var (same, by))
            {
                // It joins the game of its own entry, also when the player joined that one into another. So separating those
                // two gives each its place back. Several entries that meet here stay as they are, except the first.
                // An entry that gave way already is among them only when it names this very game by its Steam id.
                var entry = by.Where(i => i.Source == LibrarySources.File).OrderBy(standing.GaveWay).ThenBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault();
                // Or that of a place which already stands for the entry.
                var place = by.OrderByDescending(i => i.StandsFor != null).ThenBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault();
                installation = installation with { StandsFor = entry?.Id ?? place?.StandsFor };
                Join(id, entry?.GameId ?? place?.GameId ?? same);
            }
            changedInstallations[installation.Id] = installation;
            if (news.Source == LibrarySources.Steam && !entered.ContainsKey(news.SourceKey))
                newEntries.Add(new(news.Source, news.SourceKey, id));
        }

        // The file could not be read before, so its games were found already. The entry has the older id, for covers and history,
        // so the found game joins it. Only when no other entry means the same game: otherwise nobody knows which one is right.
        StoredInstallation Meet(StoredInstallation entry, FoundGame news)
        {
            if (Existing(news) is not var (same, by) || meant.Value.GetValueOrDefault(same) != 1) return entry;
            var other = Now(same);
            Join(same, news.SourceKey);
            // The id can be that of a game which is stored already. What the player said about that one counts first.
            var mine = Now(news.SourceKey);
            changedGames[news.SourceKey] = mine with { UserTitle = mine.UserTitle ?? other.UserTitle, Hidden = mine.Hidden || other.Hidden, UserInstallation = mine.UserInstallation ?? other.UserInstallation };
            foreach (var place in by.Where(i => i.State != InstallState.Missing && i.StandsFor == null)) changedInstallations[place.Id] = place with { StandsFor = entry.Id };
            return entry;
        }

        // The same game from another source, only on hard evidence: the same store id, or the same folder. Never by title.
        // By are the installations that prove it.
        (string Game, StoredInstallation[] By)? Existing(FoundGame news)
        {
            // A launcher and the search of the folders are joined afterwards, see FolderJoins.
            if (LibrarySources.IsStore(news.Source)) return null;
            // Entries of games.json start Steam themselves. Both can come first.
            if (news.Source == LibrarySources.Steam)
            {
                var starts = starters.Value[news.SourceKey].Where(i => i.Source == LibrarySources.File).ToArray();
                if (entered.GetValueOrDefault(news.SourceKey) is { } entry)
                    return (resolve(entry.GameId), [.. starts.Concat(places.Value[LibraryPlaces.Plain(news.Folder)]).Distinct().Where(i => resolve(i.GameId) == resolve(entry.GameId) && !IsAnother(i, news))]);
                if (OneGame(starts, news) is { } starter) return starter;
            }
            else if (news.Source == LibrarySources.File && SteamApp(news.Launch) is { } app &&
                OneGame([.. inSteam.Value[app]], news) is { } installed) return installed;
            // A folder holds hundreds of emulated games. Only an entry that opens the same file is the same game.
            if (news.Source == LibrarySources.Emulated) return OneGame([.. openers.Value[news.SourceKey]], news);
            // Emulated games share the folder of their emulator, so several games in one folder prove nothing. Several entries that
            // mean one game are counted in Meet.
            return news.Folder.Length == 0 || news.Source != LibrarySources.File && shared.Value.Contains(LibraryPlaces.Plain(news.Folder)) ? null : OneGame([.. places.Value[LibraryPlaces.Plain(news.Folder)].Where(i => i.Source != news.Source && !IsAnother(i, news))], news);
        }

        // Both name a game of Steam, and not the same one. That counts more than a folder: one of them only says the wrong folder.
        bool IsAnother(StoredInstallation place, FoundGame news) =>
            (news.Source == LibrarySources.Steam ? news.SourceKey : SteamApp(news.Launch)) is { } app &&
            (place.Source == LibrarySources.Steam ? place.SourceKey : SteamApp(launches.GetValueOrDefault(place.Id))) is { } other && app != other;

        // Two games of one launcher are never one, whatever their folders say.
        bool Rivals(string one, string other)
        {
            var stores = stored.Installations.Where(i => LibrarySources.IsStore(i.Source)).ToLookup(i => resolve(i.GameId), i => (i.Source, i.SourceKey));
            return one != other && stores[one].Any(a => stores[other].Any(b => a.Source == b.Source && a.SourceKey != b.SourceKey));
        }

        // The place itself, and those with the same files, also a moment ago: a copy of a game is as much another game as the game is.
        IEnumerable<(string, string)> NamesOf(FoundGame news) => (news.Mark == null ? [] : storedMark[news.Mark].Union(Earlier(news)).Select(NameOf)).Prepend(ApartPair.Name(news.Source, news.SourceKey));

        // The player has separated this place from the game. While a game is still being copied nobody can say whose copy it is. Then it joins none
        // from which the player has separated a place of this source: it could be that one, and no search ever takes a join back.
        bool IsApart(FoundGame news, string game)
        {
            if (stored.Apart.Length == 0) return false;
            return NamesOf(news).SelectMany(name => pairs.Value[name]).Any(name => IsOf(name, game)) ||
                news.Mark == null && stored.Apart.Any(pair => pair.Source == news.Source && IsOf(pair.Other, game) || pair.OtherSource == news.Source && IsOf(pair.One, game));

            bool IsOf((string, string) name, string game) => named.Value[name].Any(i => resolve(i.GameId) == game);
        }

        // Or two games, whatever places they have.
        bool AreApart(string one, string other) => stored.Apart.Length > 0 &&
            stored.Apart.Any(pair => named.Value[pair.One].Any(a => named.Value[pair.Other].Any(b => (resolve(a.GameId), resolve(b.GameId)) is var both && (both == (one, other) || both == (other, one)))));

        // What was said about the original holds for the copy too, also when the original is gone one day.
        void Inherit(FoundGame news)
        {
            if (stored.Apart.Length == 0 || news.Mark == null) return;
            var mine = ApartPair.Name(news.Source, news.SourceKey);
            // Not from the other copies of the same files: this one can be any of them, and one that has moved must be known again. And nothing about
            // a place that nobody has any more, or that is one game with this one by now, because the player has joined them.
            var alike = NamesOf(news).ToHashSet();
            var one = known.GetValueOrDefault(news.SourceKey) is { } place ? resolve(place.GameId) : null;
            newPairs.AddRange(NamesOf(news).Skip(1).SelectMany(name => pairs.Value[name]).Where(other => !alike.Contains(other) && named.Value.Contains(other) && !named.Value[other].Any(i => resolve(i.GameId) == one)).Select(other => ApartPair.Of(mine, other)).OfType<ApartPair>());
        }

        // Not when the player has separated one of them from this place. Joined by mistake, two games would mix their hours and saves. Left
        // apart by mistake, the player joins them with one press.
        (string, StoredInstallation[])? OneGame(StoredInstallation[] by, FoundGame news) =>
            by.Any(i => IsApart(news, resolve(i.GameId))) ? null :
            by.Select(i => resolve(i.GameId)).Distinct().Take(2).Count() == 1 ? (resolve(by[0].GameId), by) : null;
    }

    // Sofaro itself has given an emulated game another file, so nobody has to guess: its row, its hours, its saves and its options stay with it. Size is that of
    // the new file. A search that came first has made a game of the new file. That one becomes a part of this one.
    public static LibraryChange Refiled(LibrarySnapshot stored, string oldKey, string newKey, long size)
    {
        StoredInstallation? At(string key) => stored.Installations.FirstOrDefault(i => i.Source == LibrarySources.Emulated && i.SourceKey.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (At(oldKey) is not { } old) return LibraryChange.None;
        var mark = old.Mark?.Split('|') is [var console, ..] ? $"{console}|{Path.GetFileName(newKey).ToLowerInvariant()}|{size}" : null;
        if (At(newKey) is { } news && news.Id != old.Id)
        {
            var into = stored.Resolver()(old.GameId);
            var join = LibraryEdits.Join(stored, into, news.GameId);
            var game = stored.Games.FirstOrDefault(g => g.Id == into);
            return Followed(stored, join with
            {
                Installations = [old with { State = InstallState.Missing, Mark = null, SourceKey = $"{LibrarySnapshot.Moved}{old.Id}>{news.Id}", StandsFor = null },
                    news with { State = InstallState.Ready, UserConsole = news.UserConsole ?? old.UserConsole, StandsFor = news.StandsFor ?? old.StandsFor, Hidden = news.Hidden || old.Hidden }],
                Games = game?.UserInstallation == old.Id ? [game with { UserInstallation = news.Id }] : []
            });
        }
        StoredLaunch[] launches = [.. stored.Launches.Where(l => l.InstallationId == old.Id && l.Launch.Arguments.Any(a => a.Contains(oldKey, StringComparison.OrdinalIgnoreCase)))
            .Select(l => l with { Launch = l.Launch with { Arguments = [.. l.Launch.Arguments.Select(a => a.Replace(oldKey, newKey, StringComparison.OrdinalIgnoreCase))] } })];
        var next = old with { SourceKey = newKey, Folder = Path.GetDirectoryName(newKey) ?? old.Folder, State = InstallState.Ready, Mark = mark };
        return next == old ? LibraryChange.None : Followed(stored, LibraryChange.None with { Installations = [next], Launches = launches });
    }

    // A game that has moved is still another one than the player said, so its new place gets the pairs of the old one. Those stay too: whatever
    // comes to the old place is a new row there, and in doubt it is another game. Only the player takes a pair back.
    private static LibraryChange Followed(LibrarySnapshot stored, LibraryChange change)
    {
        if (stored.Apart.Length == 0 || change.Installations.Length == 0) return change;
        // Only places that stand in a pair. There are few, however many games have moved.
        var said = stored.Apart.SelectMany(pair => new[] { pair.One, pair.Other }).ToHashSet();
        var was = stored.Installations.Where(i => said.Contains(NameOf(i))).ToDictionary(i => i.Id, StringComparer.Ordinal);
        if (was.Count == 0) return change;
        LibrarySnapshot? next = null;
        Dictionary<(string, string), (string, string)> now = [];
        foreach (var place in change.Installations)
            if (was.GetValueOrDefault(place.Id) is { } old && NameOf(old) != NameOf(place) && (next ??= stored.With(change)).Installation(place.Id) is { } there) now[NameOf(old)] = NameOf(there);
        return now.Count == 0 ? change : change with
        {
            // Also what a copy has inherited in this same search.
            Apart = [.. stored.Apart.Concat(change.Apart).Select(pair => ApartPair.Of(now.GetValueOrDefault(pair.One, pair.One), now.GetValueOrDefault(pair.Other, pair.Other))).OfType<ApartPair>().Distinct().Except(stored.Apart)]
        };
    }

    private static (string, string) NameOf(StoredInstallation i) => ApartPair.Name(i.Source, i.SourceKey);

    private static string? SteamApp(FoundLaunch? launch) => SteamLink.AppId(launch?.Arguments.FirstOrDefault(SteamLink.Is));

    // Records compare arrays by reference.
    internal static bool Same(FoundLaunch? a, FoundLaunch b) => a != null && a.Program == b.Program &&
        a.ProcessName == b.ProcessName && a.ViaLauncher == b.ViaLauncher && a.Arguments.SequenceEqual(b.Arguments) &&
        (a.Exclude ?? []).SequenceEqual(b.Exclude ?? []);
}
