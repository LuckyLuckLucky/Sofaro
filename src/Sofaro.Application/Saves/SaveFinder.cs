namespace Sofaro.Application.Saves;

internal sealed record SaveFile(int Place, string Key, string Path, string Source, long Length, DateTime Modified, bool ReadOnly, SaveOwner Owner);

// What earlier backups say about who a file belongs to. Sure: only to this game, by what was known then.
internal sealed record SaveClaim(string GameId, string Title, string Key, string Folder, string Path, bool Sure = false)
{
    // The same file can have another key in another game, when the folder of one lies inside that of the other.
    internal string Full => System.IO.Path.Combine(Folder, Path.Replace('/', System.IO.Path.DirectorySeparatorChar)).ToUpperInvariant();
}
// Kept are the places of which this game has files in its backups, also files that it shares: they say where, not whose.
internal sealed record SaveClaims(SaveClaim[] Own, SaveClaim[] Others, PlaceNote[] Kept)
{
    internal static readonly SaveClaims None = new([], [], []);
}

internal sealed record SavePlan(string GameId, string Title, string Part, PlaceNote[] Places, SaveFile[] Files, string[] Unclear, SaveProblem[] Problems);

internal sealed record SaveScan(SavePlace[] Places, PlaceNote[] Notes, SaveFile[] Files, (int Place, SaveProblem Problem)[] Problems, SaveClassifier Owners);

// Decides whose save a path is. Certain things first: a shared file, the name of the game, the id of the console,
// what earlier backups of this game hold. Then: written while this game was played. Otherwise it stays unclear.
// A folder that only this game uses belongs to it with everything inside. When another one uses it too, the same proofs count there.
internal sealed class SaveClassifier(SavePlaces names, SaveGame game, SavePlace[] places, SaveClaims claims, SavePlaces.CoreFolders? cores = null)
{
    private readonly string[] ids = SavePlaces.ConsoleIds(game);
    private readonly HashSet<string> own = [.. claims.Own.SelectMany(c => Units(places, c, anyFolder: true))];
    private readonly HashSet<string> sure = [.. claims.Own.Where(c => c.Sure).Select(c => c.Full)];
    private readonly Dictionary<string, string[]> others = claims.Others
        .SelectMany(c => Units(places, c, c.Key.StartsWith("emulator/", StringComparison.Ordinal)).Concat(ByPath(places, c.Full)).Distinct().Select(unit => (unit, c.Title)))
        .GroupBy(c => c.unit, c => c.Title).ToDictionary(g => g.Key, g => g.Distinct().Order(StringComparer.CurrentCulture).ToArray());
    // Folders of their own in which another game has saved as well, or can.
    private readonly HashSet<string> contested = [.. places.Where(p => p.Unit == 0 && (p.Contested || claims.Others.Any(c => Inside(p, c.Full)))).Select(p => p.Key)];

    // A folder of an emulator is the same place wherever the emulator is. A folder of games is not.
    private static IEnumerable<string> Units(SavePlace[] places, SaveClaim claim, bool anyFolder) =>
        places.Where(p => p.Key == claim.Key && (anyFolder || string.Equals(p.Folder, claim.Folder, StringComparison.OrdinalIgnoreCase)))
            .Select(p => Unit(p, claim.Path));

    private static bool Inside(SavePlace place, string full) => SaveNames.Below(place.Folder, full) &&
        (place.Deep || full.IndexOf(Path.DirectorySeparatorChar, place.Folder.TrimEnd('\\', '/').Length + 1) < 0);

    private static IEnumerable<string> ByPath(SavePlace[] places, string full) =>
        places.Where(p => Inside(p, full)).Select(p => Unit(p, full[(p.Folder.TrimEnd('\\', '/').Length + 1)..].Replace(Path.DirectorySeparatorChar, '/')));

    // As a full path: after a change of settings two places can lead to the same file, and it is still one.
    internal static string Unit(SavePlace place, string path) =>
        SaveFinder.Full(place, place.Unit == 0 || SaveNames.FitsAny(place.Shared, path) ? path : SaveNames.Unit(path, place.Unit)).ToUpperInvariant();

    internal string[] OtherGames(SavePlace place, string path) =>
        [.. (others.GetValueOrDefault(Unit(place, path)) ?? []).Concat(HasTwins(place, path) ? game.Twins! : []).Distinct()];

    // The file name says it, and it does not lie in the folder of another core. "Aladdin" for two consoles is two games.
    private bool Named(SavePlace place, string path) => names.Named(game, path[(path.LastIndexOf('/') + 1)..]) && !ForeignCore(place, path);

    private bool ForeignCore(SavePlace place, string path)
    {
        if (cores == null || !place.Key.StartsWith("emulator/RetroArch/", StringComparison.Ordinal) || path.IndexOf('/') is not (> 0 and var end)) return false;
        var folder = path[..end];
        // RetroArch can also sort by the folder of the games. Then the name of the folder says nothing about the core.
        return cores.Own == null || !folder.Equals(cores.Own, StringComparison.OrdinalIgnoreCase) && cores.All.Contains(folder);
    }

    private bool HasTwins(SavePlace place, string path) =>
        game.Twins is { Length: > 0 } && place.Key.StartsWith("emulator/", StringComparison.Ordinal) && Named(place, path);

    internal SaveOwner Owner(SavePlace place, string path, HashSet<string>? played = null)
    {
        if (SaveNames.FitsAny(place.Shared, path)) return SaveOwner.Shared;
        var unit = Unit(place, path);
        if (place.Unit == 0)
            return others.ContainsKey(unit) ? SaveOwner.Shared : !contested.Contains(place.Key) || sure.Contains(unit) || played?.Contains(unit) == true ? SaveOwner.Game : SaveOwner.Unclear;
        bool mine = own.Contains(unit) || played?.Contains(unit) == true || Named(place, path) ||
            ids.Length > 0 && Plain(SaveNames.Unit(path, place.Unit)) is var plain && ids.Any(id => plain.Contains(id, StringComparison.OrdinalIgnoreCase));
        return !mine ? SaveOwner.Unclear : others.ContainsKey(unit) || HasTwins(place, path) ? SaveOwner.Shared : SaveOwner.Game;
    }

    private static string Plain(string text) => text.Replace("/", "").Replace("-", "").Replace("_", "");
}

internal sealed class SaveFinder(SaveDisk disk, SavePlaces table, IExtraSavePlaces? extra, string backups)
{
    // An outside program can take seconds, so it is asked once per backup or restore.
    private (string Game, ExtraSavePlaces Found)? asked;

    internal void Forget() => asked = null;

    // Folders behind junctions are replaced by the real ones, so a link as the save folder itself is fine.
    // Kept: see SavePlaces.Of.
    internal (SavePlace[] Places, string? Problem) Places(SaveGame game, CancellationToken stop, IEnumerable<(string Key, string Folder)>? kept = null)
    {
        List<SavePlace> places = [.. table.Of(game, disk, kept)];
        string? problem = null;
        if (extra != null)
        {
            try
            {
                var more = asked is { } known && known.Game == game.Id ? known.Found : extra.Find(game, stop);
                asked = (game.Id, more);
                problem = more.Problem;
                places.AddRange(more.Places.Select(place => place with { Key = "extra/" + place.Key }));
            }
            catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException)) { problem = error.Message; }
        }
        List<SavePlace> real = [];
        foreach (var place in places)
        {
            // A whole drive is never a save folder.
            if (!Path.IsPathFullyQualified(place.Folder)) continue;
            var folder = disk.RealOf(Path.GetFullPath(place.Folder)).TrimEnd('\\', '/');
            if (Path.GetPathRoot(folder) is { } root && folder.Length <= root.TrimEnd('\\', '/').Length) continue;
            if (!real.Any(p => p.Key == place.Key || string.Equals(p.Folder, folder, StringComparison.OrdinalIgnoreCase) && p.Deep == place.Deep))
                real.Add(place with { Folder = folder });
        }
        return ([.. real], problem);
    }

    internal SaveScan Scan(SaveGame game, SaveClaims claims, PlayedSession[] sessions, DateTimeOffset now, CancellationToken stop)
    {
        var (places, problem) = Places(game, stop, claims.Kept.Select(p => (p.Key, p.Folder)));
        var owners = new SaveClassifier(table, game, places, claims, table.Cores(game, disk));
        List<(int, SaveProblem)> problems = problem == null ? [] : [(-1, new(SaveTrouble.Tool, "", problem))];
        List<SaveFile> files = [];
        var notes = new PlaceNote[places.Length];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shelf = disk.RealOf(backups);
        for (int i = 0; i < places.Length; i++)
        {
            List<SaveFile> found = [];
            var state = Walk(i, places[i], shelf, found, problems, stop);
            // The same file can be reached through two places. The first one has it.
            found.RemoveAll(file => !seen.Add(file.Source));
            var played = Played(places[i], found, sessions, now);
            files.AddRange(found.Select(file => file with { Owner = owners.Owner(places[i], file.Path, played) }));
            notes[i] = new(places[i].Key, places[i].Folder, places[i].Found, state);
        }
        // Without a usable time nobody knows which of the unclear files this game wrote.
        if (sessions.Any(s => s.Started > now || s.Ended < s.Started) && files.FirstOrDefault(f => f.Owner == SaveOwner.Unclear && places[f.Place].Rest) is { } lost)
            problems.Add((lost.Place, new(SaveTrouble.Clock, places[lost.Place].Folder)));
        // Every folder on a missing drive says the same.
        return new(places, notes, [.. files], [.. problems.DistinctBy(p => (p.Item1 < 0 ? null : places[p.Item1].Part, p.Item2))], owners);
    }

    // Only one game runs in an emulator at a time, so what changed meanwhile is its save.
    private static HashSet<string>? Played(SavePlace place, List<SaveFile> files, PlayedSession[] sessions, DateTimeOffset now)
    {
        if (sessions.Length == 0) return null;
        // Some drives round times to two seconds. After the end an emulator can still take a moment to write.
        var times = sessions.Select(s => (From: s.Started.UtcDateTime.AddSeconds(-2),
            Until: (now < s.Ended.AddMinutes(1) ? now.AddSeconds(2) : s.Ended.AddMinutes(1)).UtcDateTime)).ToArray();
        return [.. files.Where(f => times.Any(t => f.Modified >= t.From && f.Modified <= t.Until)).Select(f => SaveClassifier.Unit(place, f.Path))];
    }

    private PlaceState Walk(int index, SavePlace place, string kept, List<SaveFile> files, List<(int, SaveProblem)> problems, CancellationToken stop)
    {
        var state = PlaceState.Read;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (disk.Find(place.Folder) is not { Folder: true }) return disk.Away(place.Folder) ? NoDrive() : PlaceState.Absent;
        }
        catch (Exception error) when (SaveDisk.Failed(error)) { return disk.Away(place.Folder) ? NoDrive() : Bad(SaveTrouble.Unreadable, place.Folder, PlaceState.Unreadable); }
        var folders = new Stack<string>([""]);
        while (folders.TryPop(out var folder))
        {
            stop.ThrowIfCancellationRequested();
            DiskEntry[] entries;
            try { entries = disk.List(Full(place, folder)); }
            catch (Exception error) when (SaveDisk.Failed(error))
            {
                state = Bad(SaveTrouble.Unreadable, Full(place, folder), PlaceState.Unreadable);
                continue;
            }
            foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                var path = folder.Length == 0 ? entry.Name : folder + "/" + entry.Name;
                if (entry.Folder && entry.Name.StartsWith(SaveNames.Work, StringComparison.OrdinalIgnoreCase)) continue;
                // The backups themselves can lie inside a save folder. They are no save.
                if (string.Equals(Full(place, path), kept, StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Folder && !place.Deep || !entry.Folder && place.Only != null && !SaveNames.FitsAny(place.Only, path)) continue;
                if (entry.Folder ? place.Only != null && !place.Only.Any(pattern => SaveNames.Leads(pattern, path)) : SaveNames.FitsAny(place.Except, path)) continue;
                // Following a link could lead anywhere, even in a circle.
                if (entry.Link) state = Worse(state, Bad(SaveTrouble.Link, Full(place, path), PlaceState.Partial));
                else if (entry.Folder) folders.Push(path);
                else if (!SaveNames.Safe(path) || !names.Add(path)) state = Worse(state, Bad(SaveTrouble.BadName, Full(place, path), PlaceState.Partial));
                else files.Add(new(index, place.Key, path, Full(place, path), entry.Length, entry.Modified, entry.ReadOnly, SaveOwner.Unclear));
            }
        }
        return state;

        PlaceState NoDrive()
        {
            problems.Add((index, new(SaveTrouble.Unreadable, Path.GetPathRoot(place.Folder)!, SaveProblem.NoDrive)));
            return PlaceState.Unreadable;
        }
        PlaceState Bad(SaveTrouble kind, string path, PlaceState result)
        {
            problems.Add((index, new(kind, path)));
            return result;
        }
        static PlaceState Worse(PlaceState a, PlaceState b) => a > b ? a : b;
    }

    internal static string Full(SavePlace place, string path) => path.Length == 0 ? place.Folder : Path.Combine(place.Folder, path.Replace('/', Path.DirectorySeparatorChar));

    // The files of the game, its mods, and what lies in the folders of its emulator without a known game.
    // Apart from each other, because each is stored and restored on its own.
    internal SavePlan[] Plans(SaveGame game, SaveScan scan, long limit)
    {
        List<SavePlan> plans = [Plan(game.Id, game.Title, SaveParts.Saves, (place, file) => place.Part == SaveParts.Saves && (file.Owner != SaveOwner.Unclear || place.Unit == 0), SaveParts.Saves)];
        var mods = Plan(game.Id, game.Title, SaveParts.Mods, (place, _) => place.Part == SaveParts.Mods, SaveParts.Mods);
        if (mods.Files.Length + mods.Problems.Length > 0) plans.Add(mods);
        if (table.Emulator(game) is { } emulator)
        {
            var rest = Plan(RestId(emulator, game), emulator, SaveParts.Rest, (place, file) => place.Rest && file.Owner == SaveOwner.Unclear && scan.Owners.OtherGames(place, file.Path).Length == 0, null);
            if (rest.Files.Length + rest.Problems.Length > 0) plans.Add(rest);
        }
        return [.. plans];

        // part: whose places also bring their problems.
        SavePlan Plan(string id, string title, string name, Func<SavePlace, SaveFile, bool> wanted, string? part)
        {
            var files = scan.Files.Where(file => wanted(scan.Places[file.Place], file)).ToArray();
            // "Safe" must never stand there because of a note alone.
            if (files.All(file => SaveNames.FitsAny(scan.Places[file.Place].Minor, file.Path))) files = [];
            var notes = scan.Notes.ToArray();
            List<SaveProblem> problems = [.. scan.Problems.Where(p => part != null && (p.Place < 0 ? part == SaveParts.Saves : scan.Places[p.Place].Part == part)).Select(p => p.Problem)];
            foreach (var group in files.GroupBy(file => file.Place))
            {
                long size = group.Sum(file => file.Length);
                if (size <= limit) continue;
                files = [.. files.Where(file => file.Place != group.Key)];
                notes[group.Key] = notes[group.Key] with { State = PlaceState.TooLarge };
                problems.Add(new(SaveTrouble.TooLarge, scan.Places[group.Key].Folder,
                    FormattableString.Invariant($"{size / 1048576.0:0.#} MB, the limit is {limit / 1048576.0:0.#} MB")));
            }
            return new(id, title, name, notes, files, name == SaveParts.Rest ? [] : Unclear(scan), [.. problems]);
        }
    }

    // As "place/path", cut to what together is one save.
    internal static string[] Unclear(SaveScan scan) => [.. scan.Files.Where(f => f.Owner == SaveOwner.Unclear && scan.Places[f.Place].Rest)
        .Select(f => SaveArchive.Entry(f.Place, SaveNames.Unit(f.Path, scan.Places[f.Place].Unit))).Distinct(StringComparer.OrdinalIgnoreCase)];

    // Two copies of an emulator have files of their own. In one history they would push out the backups of each other.
    internal static string RestId(string emulator, SaveGame game) => $"emulator:{emulator}@{Path.GetDirectoryName(game.Program)?.ToUpperInvariant()}";
}
