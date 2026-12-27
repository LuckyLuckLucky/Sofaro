using Sofaro.Core;

namespace Sofaro.Application;

// The proof that a game of the earlier launcher is this one. Several: the proof fits more than one game, so it proves nothing.
// Title: the player said yes to the question, now or in an earlier import, or it is the same name on the same console and nothing else fits. That is
// enough since 2026-12-25: all hours of the player are to come in, also for games that come back later.
public enum PriorMatch { None, Several, SteamId, File, Folder, Title }

// Taken: becomes the player's title. Ask: it differs, but nobody can say whether the player or a launcher wrote it.
// Kept: the player has another title in Sofaro, or a better proven entry gave one. Done: taken over by an earlier import.
public enum PriorTitle { Same, Taken, Ask, Kept, Done }

// "Is this the same game?" Likely: the program has the same file name too, so the answer can stand on yes beforehand.
// Same: letter for letter the same name. It is not asked, only a hidden entry is: a game must not vanish because of its name.
public sealed record PriorQuestion(string GameId, string Title, string Folder, bool Likely, bool Same = false);

// One line of the preview. With an open question Title says whether the name would be one, too. Current is the title in Sofaro now. Seconds is what this import adds to the play time.
public sealed record PriorLine(PriorGame Game, PriorMatch Match, string? GameId = null, string? Current = null,
    PriorTitle Title = PriorTitle.Same, bool Hides = false, string[]? NewLists = null, long Seconds = 0,
    PriorQuestion? Question = null)
{
    // Its hours were taken over by an earlier import.
    public bool Counted { get; init; }
}

// Everything an import would do. Nothing has happened yet. Settings is null when nothing changes there.
public sealed record PriorPlan(PriorLine[] Lines, LibraryChange Library, PriorRows Rows, Settings? Settings, string[] NewSettings, string[] Notes)
{
    public bool IsEmpty => Library.IsEmpty && Rows.IsEmpty && Settings == null;

    // Nothing was taken over before this one. Only then the settings of Lumen count.
    public bool First { get; init; }

    // How many games may have the hours of Sofaro a second time, see PriorTwice.
    public int Twice { get; init; }

    // Games that have less play time afterwards than now, and how much less.
    public PriorLess[] Less { get; init; } = [];
}

// Hours that could be in both: a game from Steam was played in Sofaro before its first import, and Playnite can take the total
// from Steam. Nobody can tell, so nothing is subtracted, but the player hears about it.
public static class PriorTwice
{
    public static string Text(int games) => games == 1 ? "1 game from Steam was already played in Sofaro. Playnite may count that time too."
        : $"{games} games from Steam were already played in Sofaro. Playnite may count that time too.";
}

public sealed record PriorLess(string GameId, long Seconds);

// Compares what the earlier launcher knew with the library. Pure: the same input gives the same plan, and after an import
// the next plan is empty. What the player set in Sofaro always wins, and a title that is only similar is never matched without asking.
public static class LumenPlan
{
    // Chosen are the entries whose title the player confirmed for this game in the preview. PlayedHere says whether Sofaro has own sessions.
    // Answers hold what the player said to the questions. One without an answer changes nothing and stays a question.
    public static PriorPlan Create(LibrarySnapshot library, PriorRows rows, Settings settings, PriorData found,
        IReadOnlySet<PriorPair> chosen, Func<string, bool> playedHere, PriorAnswers? answers = null)
    {
        var resolve = library.Resolver();
        var games = library.Games.ToDictionary(g => g.Id, StringComparer.Ordinal);
        var known = rows.Play.ToDictionary(row => row.PriorId, StringComparer.Ordinal);
        var match = new Matcher(library, resolve);
        List<PriorLine> lines = [];
        List<StoredGame> changed = [];
        List<PriorPlay> play = [];
        List<ListEntry> lists = [];
        HashSet<string> twice = new(StringComparer.Ordinal);
        var listed = rows.Lists.Select(entry => (entry.List, resolve(entry.GameId))).ToHashSet();
        var present = found.Games.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var gone = rows.Play.Where(row => found.Whole && !present.Contains(row.PriorId)).ToLookup(row => resolve(row.GameId), StringComparer.Ordinal);

        // Hours of a game that is not here must not depend on the earlier launcher being there on the day it comes.
        var kept = rows.Waiting.ToDictionary(g => g.Id, StringComparer.Ordinal);
        var matched = Apart([.. found.Games.DistinctBy(g => g.Id, StringComparer.Ordinal).Select(Filled).Select(g => (Game: g, Hit: Answered(g, match.Find(g))))]);
        var questions = Questions(library, resolve, rows, matched);
        List<PriorPair> refused = [];
        var apart = rows.Refused.Select(r => (r.PriorId, resolve(r.GameId))).ToHashSet();
        for (int i = 0; i < matched.Length; i++)
        {
            var old = matched[i].Game;
            if (!questions.TryGetValue(old.Id, out var question)) continue;
            // It fits, but not only one.
            if (question == null) matched[i].Hit = (PriorMatch.Several, null);
            else if (answers?.Yes.Contains(new(old.Id, question.GameId)) == true) matched[i].Hit = (PriorMatch.Title, question.GameId);
            else if (answers?.No.Contains(new(old.Id, question.GameId)) == true)
            {
                refused.Add(new(old.Id, question.GameId));
                questions.Remove(old.Id);
            }
            else if (question.Same && !old.Hidden) matched[i].Hit = (PriorMatch.Title, question.GameId);
        }
        lines.AddRange(matched.Where(m => m.Hit.Target == null).Select(m =>
            new PriorLine(m.Game, m.Hit.Match, Question: questions.GetValueOrDefault(m.Game.Id)) { Counted = known.ContainsKey(m.Game.Id), Title = Asked(m.Game) }));
        PriorGame[] waiting = [.. matched.Where(m => m.Hit.Target == null && m.Game.Holds &&
            // What was taken over has its own row and waits for nothing.
            !known.ContainsKey(m.Game.Id) && !(kept.TryGetValue(m.Game.Id, out var before) && before.SameAs(m.Game))).Select(m => m.Game)];
        string[] arrived = [.. matched.Where(m => m.Hit.Target != null && kept.ContainsKey(m.Game.Id)).Select(m => m.Game.Id)];
        foreach (var group in matched.Where(m => m.Hit.Target != null).GroupBy(m => resolve(m.Hit.Target!), StringComparer.Ordinal))
        {
            var id = group.Key;
            if (!games.TryGetValue(id, out var game)) continue;
            // The best proof first. It decides when two entries of one game disagree.
            var entries = group.OrderBy(m => m.Hit.Match).ThenByDescending(m => m.Game.Seconds).ThenBy(m => m.Game.Id, StringComparer.Ordinal).ToArray();
            var next = game;
            // A second entry the player hid does not hide the game itself.
            bool hides = !game.Hidden && entries.All(e => e.Game.Hidden && !Done(e.Game, e.Hit.Target!));
            if (hides) next = next with { Hidden = true };
            long grown = 0;
            foreach (var (old, hit) in entries)
            {
                bool done = Done(old, hit.Target!);
                var title = Title(old, next, done);
                var current = title == PriorTitle.Kept ? next.Shown : game.Shown;
                if (title == PriorTitle.Taken) next = next with { UserTitle = old.Title };

                string[] news = done ? [] : [.. old.Lists.Where(list => listed.Add((list, id)))];
                lists.AddRange(news.Select(list => new ListEntry(list, hit.Target!)));

                var before = known.GetValueOrDefault(old.Id);
                var row = Play(old, done ? before!.GameId : hit.Target!, before);
                if (before == null && row.Seconds > 0 && old.SteamId != null && playedHere(id)) twice.Add(id);
                if (row != before) play.Add(row);
                long more = row.Seconds - (done ? before!.Seconds : 0);
                // Only an entry that was here before can have taken in another one. The hours of a new one say nothing: it can be
                // the same game added again. Too many hours are the smaller mistake.
                grown += before == null ? 0 : row.Seconds - before.Seconds;
                lines.Add(new(old, hit.Match, id, current, title, hides, news, more));
            }
            // An entry that vanished was joined into another one, which grew by all of its time, or the player removed it.
            // In the first case its time is already counted.
            foreach (var row in gone[id])
            {
                if (row.Seconds == 0 || apart.Contains((row.PriorId, id))) continue;
                if (grown < row.Seconds)
                {
                    // It is gone and nobody took it in. Without this note a game that is played on would swallow it later.
                    refused.Add(new(row.PriorId, row.GameId));
                    continue;
                }
                grown -= row.Seconds;
                play.Add(row with { Seconds = 0 });
            }
            if (next != game) changed.Add(next);
        }

        // Settings are only taken by the first import. Later the player may have gone back to a default on purpose.
        // Only the row of a game says that there was one, so without a game they wait.
        List<string> names = [];
        bool first = !rows.Imported;
        var taken = first ? Take(settings, found.Settings, names) : settings;
        var notes = found.Notes;
        if (taken != settings && play.Count == 0)
        {
            (taken, names) = (settings, []);
            notes = [.. notes, "Your settings from Lumen are taken over together with the first game that is found."];
        }
        // Whole games are compared, because an entry can lose what another one of the same game gained.
        var (now, after) = (Totals(rows.Play), Totals(rows.With(new([.. play], [])).Play));
        PriorLess[] less = [.. now.Where(row => games.ContainsKey(row.Key) && row.Value > after[row.Key])
            .Select(row => new PriorLess(row.Key, row.Value - after[row.Key])).OrderBy(row => row.GameId, StringComparer.Ordinal)];
        return new([.. lines.OrderBy(l => l.Game.Title, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Game.Id, StringComparer.Ordinal)],
            LibraryChange.None with { Games = [.. changed] }, new([.. play], [.. lists]) { Waiting = waiting, WaitingGone = arrived, Refused = [.. refused] }, taken == settings ? null : taken, [.. names], notes) { Less = less, First = first, Twice = twice.Count };

        Dictionary<string, long> Totals(PriorPlay[] all)
        {
            // Every game that had a row, so one whose last row moves away counts as 0.
            var sums = rows.Play.Select(row => resolve(row.GameId)).Distinct(StringComparer.Ordinal).ToDictionary(id => id, _ => 0L, StringComparer.Ordinal);
            foreach (var row in all) sums[resolve(row.GameId)] = sums.GetValueOrDefault(resolve(row.GameId)) + row.Seconds;
            return sums;
        }

        // A time that is gone there or cannot be read any more is no reason to lose the one that waits here.
        PriorGame Filled(PriorGame old) => !kept.TryGetValue(old.Id, out var ours) ? old
            : old with { Seconds = old.Seconds == 0 ? ours.Seconds : old.Seconds, LastPlayed = old.LastPlayed ?? ours.LastPlayed };

        // Two games can share one folder, for example in a collection. Then only their own files tell them apart.
        (PriorGame Game, (PriorMatch Match, string? Target) Hit)[] Apart((PriorGame Game, (PriorMatch Match, string? Target) Hit)[] all)
        {
            var together = all.Where(m => m.Hit.Target != null && m.Game.Files.Length > 0).ToLookup(m => resolve(m.Hit.Target!), StringComparer.Ordinal);
            return [.. all.Select(m => m.Hit.Match == PriorMatch.Folder && m.Game.Files.Length > 0 &&
                together[resolve(m.Hit.Target!)].Any(o => !o.Game.Files.Select(Tidy).Intersect(m.Game.Files.Select(Tidy), StringComparer.OrdinalIgnoreCase).Any())
                    ? (m.Game, (PriorMatch.Several, null)) : m)];
        }

        // Once per game. If the entry belongs to another game now, that one has not had its turn.
        bool Done(PriorGame old, string target) => known.TryGetValue(old.Id, out var row) && resolve(row.GameId) == resolve(target);

        // What was taken over once stays with its game, also when the player's yes was the only link between them.
        (PriorMatch Match, string? Target) Answered(PriorGame old, (PriorMatch Match, string? Target) hit) =>
            hit.Match == PriorMatch.None && known.TryGetValue(old.Id, out var row) && games.ContainsKey(resolve(row.GameId))
                ? (PriorMatch.Title, row.GameId) : hit;

        // The name belongs to the question: with a yes the player can choose it in the same import. Later it is too late.
        PriorTitle Asked(PriorGame old) => questions.GetValueOrDefault(old.Id) is { } question && games.TryGetValue(question.GameId, out var game) && Title(old, game, done: false) == PriorTitle.Ask
            ? PriorTitle.Ask : PriorTitle.Same;

        PriorTitle Title(PriorGame old, StoredGame now, bool done)
        {
            if (old.Title == now.Shown) return PriorTitle.Same;
            if (now.UserTitle != null) return PriorTitle.Kept;
            if (chosen.Contains(new(old.Id, now.Id))) return PriorTitle.Taken;
            if (done) return PriorTitle.Done;
            if (old.OwnTitle) return PriorTitle.Taken;
            return Plain(old.Title) == Plain(now.Title) ? PriorTitle.Same : PriorTitle.Ask;
        }

        PriorPlay Play(PriorGame old, string target, PriorPlay? before)
        {
            if (before == null) return new(old.Id, target, old.Seconds, old.LastPlayed);
            // A time that is gone there or cannot be read any more is no reason to lose the one we have.
            if (old.Seconds == 0) return before with { GameId = target };
            // Playnite can take the total from Steam, and that one already holds the hours played through Sofaro.
            if (old.SteamId != null && old.Seconds > before.Seconds && (playedHere(resolve(before.GameId)) || playedHere(resolve(target))))
                return before with { GameId = target };
            return new(old.Id, target, old.Seconds, old.LastPlayed ?? before.LastPlayed);
        }
    }

    // Which entries without any proof can be asked about: every word and number of the title, the same kind of game, and only one
    // game and one entry that fit each other. Null as the answer: several fit.
    private static Dictionary<string, PriorQuestion?> Questions(LibrarySnapshot library, Func<string, string> resolve, PriorRows rows,
        (PriorGame Game, (PriorMatch Match, string? Target) Hit)[] matched)
    {
        var questions = new Dictionary<string, PriorQuestion?>(StringComparer.Ordinal);
        var open = matched.Where(m => m.Hit.Match == PriorMatch.None && m.Game.Kind != null)
            .GroupBy(m => (Key: NameKey.Of(NameKey.Short(m.Game.Title)), Kind: Consoles.Family(m.Game.Kind!))).Where(g => g.Key.Key.Length > 0 && g.Any(m => m.Game.Holds)).ToArray();
        if (open.Length == 0) return questions;

        var titles = library.Games.Where(g => resolve(g.Id) == g.Id).ToDictionary(g => g.Id, StringComparer.Ordinal);
        var places = library.Installations.Where(new LibraryPlaces(library).Counts)
            .Where(i => titles.ContainsKey(resolve(i.GameId))).ToLookup(i => resolve(i.GameId), StringComparer.Ordinal);
        var ours = places.SelectMany(place => new[] { titles[place.Key].Title, titles[place.Key].Shown }
                .SelectMany(title => place.Select(i => (Key: NameKey.Of(NameKey.Short(title)), Kind: KindOf(i), Game: place.Key))))
            .Distinct().ToLookup(row => (row.Key, row.Kind), row => row.Game);
        var steam = library.Entries.Where(e => e.Store == LibrarySources.Steam).Select(e => resolve(e.GameId)).ToHashSet(StringComparer.Ordinal);
        // A game that has the hours of one entry does not get those of a second one by its name.
        var taken = rows.Play.Select(row => resolve(row.GameId)).Concat(matched.Where(m => m.Hit.Target != null).Select(m => resolve(m.Hit.Target!)))
            .ToHashSet(StringComparer.Ordinal);
        var refused = rows.Refused.Select(r => (r.PriorId, resolve(r.GameId))).ToHashSet();
        var programs = library.Launches.ToLookup(l => l.InstallationId, l => l.Launch.Program, StringComparer.Ordinal);
        foreach (var group in open)
        {
            var fits = ours[group.Key].ToArray();
            if (fits.Length == 0) continue;
            if (fits.Length > 1 || group.Count() > 1)
            {
                foreach (var one in group.Where(m => m.Game.Holds)) questions[one.Game.Id] = null;
                continue;
            }
            var (old, id) = (group.Single().Game, fits[0]);
            // Without a match by its Steam id a game from Steam is another one.
            if (taken.Contains(id) || (old.SteamId != null && steam.Contains(id)) || refused.Contains((old.Id, id))) continue;
            var place = places[id].OrderBy(i => i.State).ThenBy(i => i.Id, StringComparer.Ordinal).First(i => KindOf(i) == Consoles.Family(old.Kind!));
            var names = places[id].SelectMany(i => programs[i.Id].Append(i.SourceKey)).Select(Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            questions[old.Id] = new(id, titles[id].Shown, place.Folder, old.Files.Select(Name).Any(name => name.Length > 0 && names.Contains(name)),
                Plain(old.Title) is { Length: > 0 } own && (own == Plain(titles[id].Title) || own == Plain(titles[id].Shown)));
        }
        return questions;

        static string Name(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
    }

    // A port knows its original console, but it is no emulated game.
    private static string KindOf(StoredInstallation place) =>
        place.Source == LibrarySources.Recomp || place.Console == PriorGame.Recompilation ? PriorGame.Recompilation : Consoles.Family(place.Console ?? PriorGame.Pc);

    // Differences nobody would call another title: case, spaces, punctuation and trade marks.
    private static string Plain(string title) => string.Concat(title.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    internal static Settings Take(Settings now, PriorSettings old) => Take(now, old, []);

    // Only where Lumen holds a choice and Sofaro still has its default.
    private static Settings Take(Settings now, PriorSettings old, List<string> names)
    {
        Settings plain = new();
        PriorSettings untouched = new();
        var next = now;
        // Lumen's "large" and "extra large" are 1.15 and 1.3 times the normal size. Our "large" is the nearest to both.
        if (old.TextSize is 2 or 3 && now.TextFactor == plain.TextFactor) Set("Text size", next with { TextFactor = SettingsMenu.TextSizes[1].Factor });
        if (old.ReducedMotion && !now.ReducedMotion) Set("Reduced motion", next with { ReducedMotion = true });
        if (old.PadGlyphs == "playstation" && now.Symbols == plain.Symbols) Set("Button symbols", next with { Symbols = ButtonSymbols.PlayStation });
        if (old.SwapAB && !now.SwapConfirm) Set("Swap A and B", next with { SwapConfirm = true });
        if (old.RepeatDelayMs != untouched.RepeatDelayMs && now.RepeatDelayMs == plain.RepeatDelayMs)
            // Sofaro offers steps of 50 from 150 to 1000.
            Set("Delay before repeating", next with { RepeatDelayMs = (Math.Clamp(old.RepeatDelayMs, 150, 1000) + 25) / 50 * 50 });
        return next;

        void Set(string name, Settings value)
        {
            if (value == next) return;
            next = value;
            names.Add(name);
        }
    }

    // Looks a game up by hard evidence only, the strongest first.
    private sealed class Matcher
    {
        private readonly Func<string, string> resolve;
        private readonly Dictionary<string, List<string>> steam = new(StringComparer.Ordinal), files = new(StringComparer.OrdinalIgnoreCase),
            folders = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> onSteam = new(StringComparer.Ordinal);

        public Matcher(LibrarySnapshot library, Func<string, string> resolve)
        {
            this.resolve = resolve;
            foreach (var entry in library.Entries)
                if (entry.Store == LibrarySources.Steam) Add(steam, entry.StoreId, entry.GameId);
            var launches = library.Launches.ToLookup(l => l.InstallationId, StringComparer.Ordinal);
            foreach (var place in library.Installations)
            {
                if (place.Source == LibrarySources.Steam) Add(steam, place.SourceKey, place.GameId);
                bool shared = false;
                foreach (var launch in launches[place.Id].Select(l => l.Launch))
                {
                    var starts = launch.Arguments.Where(SteamLink.Is).ToArray();
                    foreach (var app in starts.Select(SteamLink.AppId).OfType<string>()) Add(steam, app, place.GameId);
                    // With a file in the arguments the program and its folder belong to an emulator and prove nothing.
                    var own = launch.Arguments.Select(a => a.Trim('"')).Where(Rooted).ToArray();
                    // The same goes for a program that is told by name which game to start. Its folder may still be the game's
                    // own, when a source found it by searching that folder. The address of Epic is for the launcher, as that of Steam.
                    bool told = starts.Length == 0 && launch.Arguments.Any(argument => PriorGame.NamesAGame(argument) && !(place.Source is LibrarySources.Epic or LibrarySources.Xbox && LauncherLink.Is(argument)));
                    shared |= own.Length > 0 || (told && (place.Source is LibrarySources.File or LibrarySources.Manual ||
                        !Tidy(launch.Program).StartsWith(Tidy(place.Folder) + '\\', StringComparison.OrdinalIgnoreCase)));
                    foreach (var file in own) Add(files, file, place.GameId);
                    if (own.Length == 0 && starts.Length == 0 && !told && !launch.ViaLauncher) Add(files, launch.Program, place.GameId);
                }
                if (Rooted(place.SourceKey) && place.Source != LibrarySources.Local) Add(files, place.SourceKey, place.GameId);
                if (!shared && place.Folder.Length > 0) Add(folders, place.Folder, place.GameId);
            }
            onSteam.UnionWith(steam.Values.SelectMany(ids => ids).Select(resolve));

            static void Add(Dictionary<string, List<string>> index, string key, string game)
            {
                key = Tidy(key);
                if (!index.TryGetValue(key, out var ids)) index[key] = ids = [];
                ids.Add(game);
            }
        }

        // Target is the game of the installation itself. If it was joined into another one, undoing that keeps its values.
        public (PriorMatch Match, string? Target) Find(PriorGame old)
        {
            if (old.SteamId != null && steam.TryGetValue(old.SteamId, out var ids)) return One(PriorMatch.SteamId, ids);
            // Steam puts some games into one folder. With another app id it is another game, whatever the folder says.
            bool Other(string id) => old.SteamId != null && onSteam.Contains(resolve(id));
            var byFile = old.Files.SelectMany(file => files.GetValueOrDefault(Tidy(file)) ?? []).Where(id => !Other(id)).ToList();
            if (byFile.Count > 0) return One(PriorMatch.File, byFile);
            var byFolder = old.Folder == null ? [] : (folders.GetValueOrDefault(Tidy(old.Folder)) ?? []).Where(id => !Other(id)).ToList();
            return byFolder.Count > 0 ? One(PriorMatch.Folder, byFolder) : (PriorMatch.None, null);
        }

        private (PriorMatch, string?) One(PriorMatch match, List<string> ids) =>
            ids.Select(resolve).Distinct(StringComparer.Ordinal).Count() == 1 ? (match, ids.Order(StringComparer.Ordinal).First()) : (PriorMatch.Several, null);
    }

    private static string Tidy(string path) => path.Replace('/', '\\').TrimEnd('\\');

    // Written by hand, because the answer must not depend on the system the tests run on.
    private static bool Rooted(string path) =>
        (path.Length > 2 && path[1] == ':' && path[2] is '\\' or '/') || path.StartsWith(@"\\", StringComparison.Ordinal);
}
