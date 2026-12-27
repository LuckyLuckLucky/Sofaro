namespace Sofaro.Application.Saves;

// PlaceBytes: more than this in one folder is reported and left out of automatic backups.
// Reserve: an automatic backup leaves this much free. On a drive that is full to the last byte no game can save any more.
public sealed record BackupLimits(long PlaceBytes = 2L << 30, long LowSpace = 2L << 30, long Reserve = 500L << 20)
{
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan QuietAtMost { get; init; } = TimeSpan.FromMinutes(2);
}

// Backs up saves and brings them back.
// Every method takes its time and belongs on a worker. None of them throws for a problem with files:
// the result says what happened. Two of them never run at the same time, not even in two Sofaros.
public sealed partial class SaveBackups
{
    private const string DriveFull = "The drive for backups is full";
    // A folder that is not found is reported this often and this long. If the game saves somewhere else all the time, the new state
    // counts then. Otherwise no backup would ever be complete again. The last backup of the old folder stays.
    private const int WarnTimes = 3;
    private static readonly TimeSpan WarnFor = TimeSpan.FromDays(7);
    private readonly SaveDisk disk;
    private readonly SaveShelf shelf;
    private readonly SavePlaces places;
    private readonly SaveFinder finder;
    private readonly TimeProvider clock;
    private readonly BackupLimits limits;
    internal TimeProvider Clock => clock;
    private readonly Func<(string Name, string? Path)[]> running;
    private readonly Func<TimeSpan, CancellationToken, bool> pause;

    // root holds the backups, owed the notes about what still needs one. owed belongs into the profile.
    // running lists all programs of this PC. pause waits and says whether to go on, tests let it move their clock.
    public SaveBackups(string root, string owed, SavePlaces places, SaveDisk disk, Func<(string Name, string? Path)[]> running, TimeProvider clock,
        IExtraSavePlaces? extra = null, KeepRules? keep = null, BackupLimits? limits = null, Func<TimeSpan, CancellationToken, bool>? pause = null)
    {
        this.disk = disk;
        this.places = places;
        this.running = running;
        this.clock = clock;
        this.limits = limits ?? new();
        this.pause = pause ?? ((time, stop) => !stop.WaitHandle.WaitOne(time));
        shelf = new(disk, Path.GetFullPath(root), clock, keep ?? new(), Path.GetFullPath(owed));
        finder = new(disk, places, extra, shelf.Root);
    }

    // A second copy of all backups. Null: without.
    public SaveMirror? Mirror
    {
        get;
        init
        {
            field = value;
            shelf.Cleaning = value == null ? null : value.Cleaning;
        }
    }

    // How many of the newest automatic ones stay for each save. All other rules stay as they are, and nothing goes before the next backup.
    // Can be said in every picture.
    public int Newest
    {
        set
        {
            int most = value <= 0 ? int.MaxValue : value;
            if (shelf.Rules.Automatic != most) shelf.Rules = shelf.Rules with { Automatic = most };
        }
    }

    // Notes that this session needs a backup. Quick, so call it before the session itself is closed: then no cut
    // between the end of the game and the worker can lose it. False when it could not be written: then it is due only in memory.
    // The id is enough: what an older id of a joined game owes comes together at the backup.
    public bool Owe(string gameId, PlayedSession session) => shelf.AddDue([gameId], session).Written;

    // Its program, when the game is played with an emulator. Several games share the save folders of one.
    public string? EmulatorProgram(SaveGame game) => places.Emulator(game) == null ? null : game.Program;

    // After a game has ended. Notes it too, so a Sofaro that is closed meanwhile does it at the next start.
    // Patient: waits up to two minutes for the end of its programs. Later one look is enough, a launcher can stay open for hours.
    public BackupResult AfterGame(SaveGame game, PlayedSession session, CancellationToken stop, bool patient = true)
    {
        PlayedSession[] sessions = [];
        return Guard(game, stop, game =>
        {
            if (!patient && Runs(game, helpers: false)) return new(BackupOutcome.StillRunning, []);
            var result = WaitUntilQuiet(game, stop, out bool changing) ?? Locked(stop, () =>
                // Waiting for the turn can take minutes, and the player may have started it again.
                Runs(game, helpers: false) ? new(BackupOutcome.StillRunning, []) : Backup(game, BackupKind.Automatic, sessions, changing, stop));
            // What was only locked or still changing can be whole a moment later, so it is tried again. So can what lies on a missing drive.
            bool later = result.Outcome == BackupOutcome.Incomplete && result.Problems.Any(Passing);
            if (!later && !result.Owes && result.Outcome is (BackupOutcome.Stored or BackupOutcome.Incomplete or BackupOutcome.Unchanged or BackupOutcome.NoSaves)) shelf.EndDue(game.Ids, sessions);
            return result;
        }, first: () => sessions = shelf.AddDue(game.Ids, session).Sessions, played: session.Ended);
    }

    private static bool Passing(SaveProblem problem) => problem.Kind is SaveTrouble.Locked or SaveTrouble.Changing || problem.Detail == SaveProblem.NoDrive;

    // "Back up now". While the game runs this is only a snapshot. Running: the session until now, for a game that is known to run. The list of the
    // programs alone cannot say that for sure, and in a folder with the saves of many games only the time says which new files are its own.
    // The session is not noted as due: its end does that.
    public BackupResult Now(SaveGame game, CancellationToken stop, PlayedSession? running = null) => Guard(game, stop, game =>
        Locked(stop, () => Backup(game, running != null || Runs(game, helpers: false) ? BackupKind.Snapshot : BackupKind.Manual, running is { } session ? new[] { session } : [], false, stop)), extra: running != null);

    // Backups that a closed or crashed Sofaro still owes. Call AfterGame with the last session of each.
    public DueBackup[] Due() => Asked(shelf.Due) ?? [];

    // The last answer of Due can miss one, because its note was held.
    internal bool DueHeld => shelf.DueHeld;

    // For games that no longer exist in the library.
    public void ForgetDue(string gameId) => Asked(() => { shelf.ClearDue(gameId); return ""; });

    // For a joined game: how the last backup went under any of its ids, and the last good one of them all.
    public SaveStatus? Status(SaveGame game) => Asked(() =>
    {
        var all = game.Ids.Select(shelf.Status).OfType<SaveStatus>().ToArray();
        return all.MaxBy(s => s.Checked) is { } last ? last with { Good = all.Max(s => s.Good) } : null;
    });

    // Newest first. For "unassigned" the backups of the emulator, for files whose game nobody knows.
    // Also what was made while this game was joined into another one, after they are separated again.
    public BackupVersion[] Versions(SaveGame game, string part = SaveParts.Saves) => Asked(() =>
    {
        var own = shelf.Versions(Ids(game, part), part);
        BackupVersion[] joined = part == SaveParts.Rest ? [] : [.. shelf.JoinedInto(game.Id).Except(game.Ids).SelectMany(id => shelf.Versions([id], part)).Where(v => IsOf(game, v.Note))];
        // Numbers count only inside of one folder.
        return joined.Length == 0 ? own : [.. own.Concat(joined).OrderByDescending(v => v.Note?.Time ?? DateTimeOffset.MinValue)];
    }) ?? [];

    // Whether it may be restored for this game. Both have to say it, the backup and the note of Sofaro.
    private bool IsOf(SaveGame game, SaveNote? note) => note != null && (Ids(game, note.Part).Contains(note.GameId) ||
        note.Part != SaveParts.Rest && note.Also?.Contains(game.Id) == true && shelf.JoinedInto(game.Id).Contains(note.GameId));

    // A pinned backup stays until the player unpins it.
    public bool Pin(BackupVersion version, bool pinned) => Asked(() => { shelf.Pin(version, pinned); return "done"; }) != null;

    private string[] Ids(SaveGame game, string part) =>
        part != SaveParts.Rest ? game.Ids : places.Emulator(game) is { } emulator ? [SaveFinder.RestId(emulator, game)] : [game.Id];

    private static T? Asked<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception error) when (SaveDisk.Failed(error)) { return null; }
    }

    // In doubt it runs. Helpers are launchers that may stay open after the game. They only matter for a restore,
    // and so does another copy of the same program: it can use the same folder of the user.
    private bool Runs(SaveGame game, bool helpers) => Running(game, helpers) != null;

    // The name of the program, or an empty one when Windows did not tell.
    private string? Running(SaveGame game, bool helpers)
    {
        (string Name, string? Path)[] programs;
        try { programs = running(); }
        catch (Exception error) when (error is not OutOfMemoryException) { return ""; }
        var names = places.Programs(game);
        var allowed = (game.Helpers ?? []).Select(SavePlaces.WithoutExe).ToArray();
        // The folder of an emulator, not the one with its games.
        var home = places.Emulator(game) == null ? game.Folder : Path.GetDirectoryName(game.Program);
        string[] folders = !string.IsNullOrEmpty(home) && Path.IsPathFullyQualified(home) && !IsRoot(home) ? [home, disk.Real(home)] : [];
        return programs.Where(p => (helpers || !allowed.Contains(SavePlaces.WithoutExe(p.Name), StringComparer.OrdinalIgnoreCase)) &&
            (SaveNames.FitsAny(names, SavePlaces.WithoutExe(p.Name)) || p.Path is { } path && folders.Any(folder => SaveNames.Below(folder, path)) ||
                // Another program can have the same name, so after a game the path decides if Windows tells it.
                (helpers || p.Path == null) && game.OwnProgram && SavePlaces.WithoutExe(p.Name).Equals(SavePlaces.WithoutExe(game.Program), StringComparison.OrdinalIgnoreCase))).Select(p => p.Name).FirstOrDefault();

        static bool IsRoot(string folder) => Path.GetPathRoot(folder) is { } drive && folder.TrimEnd('\\', '/').Length <= drive.TrimEnd('\\', '/').Length;
    }

    // Null: go on. Changing: the files never came to rest, so the backup cannot count as complete.
    private BackupResult? WaitUntilQuiet(SaveGame game, CancellationToken stop, out bool changing)
    {
        changing = false;
        var begin = clock.GetTimestamp();
        var since = begin;
        string? before = null;
        bool runs;
        while (true)
        {
            runs = Runs(game, helpers: false);
            var now = Listing(game, stop);
            if (runs || now != before) since = clock.GetTimestamp();
            before = now;
            if (!runs && clock.GetElapsedTime(since) >= limits.Quiet) return null;
            if (clock.GetElapsedTime(begin) >= limits.QuietAtMost) break;
            if (!pause(TimeSpan.FromSeconds(1), stop)) throw new OperationCanceledException(stop);
        }
        changing = true;
        return runs ? new(BackupOutcome.StillRunning, []) : null;
    }

    // Names, sizes and times of everything that can belong to the game.
    private string Listing(SaveGame game, CancellationToken stop) =>
        string.Join('\n', finder.Scan(game, SaveClaims.None, [], clock.GetUtcNow(), stop).Files.Select(f => $"{f.Source}|{f.Length}|{f.Modified.Ticks}"));

    private BackupResult Locked(CancellationToken stop, Func<BackupResult> work)
    {
        using var held = shelf.Enter(time => pause(time, stop));
        if (held != null) return work();
        stop.ThrowIfCancellationRequested();
        return new(BackupOutcome.Busy, []);
    }

    // With the names it had before. When they cannot be read right now, this fails: without them a save under an old name would look as
    // if it had never been there.
    private SaveGame Known(SaveGame game)
    {
        var notes = game.Ids.Select(shelf.Names).ToArray();
        return game with
        {
            OldNames = [.. notes.SelectMany(note => note.Names).Where(name => name != null && SaveNames.Safe(name) && !name.Contains('/')).Distinct(StringComparer.OrdinalIgnoreCase)],
            NamesLost = notes.Any(note => note.Lost)
        };
    }

    private const int MostNames = 10;

    // An old one goes when there are many, but never while something lies in its folder.
    private string[] NamesOf(SaveGame game) => [.. places.Names(game).Concat(game.OldNames ?? []).Distinct(StringComparer.OrdinalIgnoreCase)
        .Where((name, i) => i < MostNames || places.HoldsAnything(game, name, disk))];

    // With its names, written down before anything else happens, so the next backup finds the save even if this one is cut off.
    // Two of them can start at the same time, also in another Sofaro, so writing waits for its turn. Null: the turn never came.
    private SaveGame? Remembered(SaveGame game, CancellationToken stop)
    {
        game = Known(game);
        if (News(game) == null) return game;
        using var held = shelf.Enter(time => pause(time, stop));
        if (held == null)
        {
            stop.ThrowIfCancellationRequested();
            return null;
        }
        game = Known(game); // The one before can have written some.
        if (News(game) is { } note) shelf.SetNames(game.Id, note);
        return game;
    }

    // Null when it is written down already.
    private SaveNamesNote? News(SaveGame game)
    {
        var note = new SaveNamesNote(NamesOf(game), game.NamesLost && Unnamed(game).Any());
        if (note.Names.Length == 0 && !note.Lost) return null;
        var before = shelf.Names(game.Id);
        return before.Names.SequenceEqual(note.Names) && before.Lost == note.Lost && shelf.HasNames(game.Id) ? null : note;
    }

    // Folders of the user in which this game has saved under a name that nobody knows any more. The backup only says that something
    // is missing. It opens no folder: it is a file that anybody can have made.
    private IEnumerable<string> Unnamed(SaveGame game)
    {
        var names = NamesOf(game).Select(name => name.ToLowerInvariant()).ToHashSet();
        return shelf.Versions(game.Ids, SaveParts.Saves).Where(v => v.Note != null).SelectMany(v => v.Note!.Files.Select(f => f.Place).Distinct().Select(i => v.Note.Places[i]))
            .Where(place => place.Key.StartsWith("user/", StringComparison.Ordinal) && !names.Contains(place.Key[(place.Key.LastIndexOf('/') + 1)..]))
            .Select(place => place.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Where(folder => disk.Away(folder) || disk.HoldsAnything(folder));
    }

    // First: what has to happen even if nothing else works. Played: the end of the session this backup is for.
    private BackupResult Guard(SaveGame game, CancellationToken stop, Func<SaveGame, BackupResult> work, Action? first = null, DateTimeOffset? played = null, bool extra = false)
    {
        BackupResult result;
        finder.Forget();
        bool known = false;
        try
        {
            first?.Invoke();
            if (Remembered(game, stop) is { } named)
            {
                game = named;
                known = true;
                result = work(game);
            }
            else result = new(BackupOutcome.Busy, []);
        }
        catch (OperationCanceledException) { return new(BackupOutcome.Stopped, []); }
        catch (Exception error) when (SaveDisk.Failed(error) || error is InvalidDataException)
        {
            bool full = SaveDisk.Full(error);
            result = new(BackupOutcome.Failed, [], Message: full ? DriveFull : error.Message, LowSpace: full);
        }
        // What a copy during a game says is not the state of the last backup.
        if (extra) return result;
        try
        {
            var now = clock.GetLocalNow();
            bool safe = result.Version?.Good == true;
            var before = shelf.Status(game.Id);
            shelf.SetStatus(game.Id, new(safe ? now : before?.Good, now, result.Outcome, result.Problems, result.Message,
                !known ? before?.Names : NamesOf(game) is { Length: > 0 } names ? names : null,
                // They stay in the details until there is a new backup, and also when the same session is only tried once more.
                result.Outcome is BackupOutcome.Stored or BackupOutcome.Incomplete && result.Version != null
                    ? result.Losses ?? (played != null && before?.Played == played ? before.Losses : null) : before?.Losses, played));
        }
        catch (Exception error) when (SaveDisk.Failed(error)) { } // The result still says it.
        return result;
    }

    // Holding the lock. The result is that of the saves; mods and unassigned files add their problems.
    private BackupResult Backup(SaveGame game, BackupKind kind, PlayedSession[] sessions, bool changing, CancellationToken stop)
    {
        // Half new and half old: a backup of that would look like a good one.
        if (OpenFor(game)) return new(BackupOutcome.RestoreOpen, []);
        var claims = shelf.Claims(game, strict: false);
        SavePlan[] Plans() => finder.Plans(game, finder.Scan(game, claims, sessions, clock.GetUtcNow(), stop), limits.PlaceBytes);
        BackupResult? saves = null;
        List<SaveProblem> more = [];
        bool low = false, owes = false;
        foreach (var part in Plans().Select(plan => plan.Part))
        {
            if (part != SaveParts.Saves && kind == BackupKind.Snapshot) continue;
            BackupResult result;
            try { result = Store(() => Plans().FirstOrDefault(plan => plan.Part == part), game, kind, changing, stop); }
            catch (Exception error) when (part != SaveParts.Saves && (SaveDisk.Failed(error) || error is InvalidDataException))
            {
                result = new(BackupOutcome.Failed, [new(SaveTrouble.Unreadable, part, error.Message)]);
            }
            if (part == SaveParts.Saves) saves = result;
            else
            {
                // A drive that is away is away for every part, and the save has said it already.
                more.AddRange(result.Problems.Except(saves!.Problems).Select(p => p with { Part = part }));
                // The save itself can be safe all the same. But nobody may believe that this part is.
                owes |= result.Outcome == BackupOutcome.Failed || result.Problems.Any(Passing);
                if (result.Outcome != BackupOutcome.Failed) continue;
                low |= result.LowSpace;
                if (result.LowSpace) more.Add(new(SaveTrouble.NoRoom, SaveTexts.Part(part)) { Part = part });
            }
        }
        return saves! with { Problems = [.. saves!.Problems.Concat(more).Distinct()], LowSpace = saves.LowSpace || low, Owes = owes };
    }

    // Stores one plan. Asks for it again when files changed while they were read.
    private BackupResult Store(Func<SavePlan?> ask, SaveGame game, BackupKind kind, bool changing, CancellationToken stop)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (ask() is not { } plan) return new(BackupOutcome.NoSaves, []);
            var versions = shelf.Versions(Ids(game, plan.Part), plan.Part);
            var good = versions.FirstOrDefault(v => v.Good && v.Note!.Kind is BackupKind.Automatic or BackupKind.Manual);
            List<SaveProblem> problems = [.. plan.Problems];
            // A folder that vanished with its drive must not look like a player who deleted everything. A place the game no longer uses is
            // reported once, or no backup would ever be complete again.
            var held = good == null ? [] : good.Note!.Places.Where((_, index) => good.Note.Files.Any(f => f.Place == index)).ToArray();
            if (kind != BackupKind.BeforeRestore)
                foreach (var place in held)
                    if (Gone(place) && !Over(place)) problems.Add(new(SaveTrouble.Missing, place.Folder));
            // This warning has no end while the folder is there: the game can go on saving in it.
            if (kind != BackupKind.BeforeRestore && game.NamesLost && plan.Part == SaveParts.Saves)
                problems.AddRange(Unnamed(game).Select(folder => new SaveProblem(SaveTrouble.Missing, folder)).Except(problems));
            PlaceNote[] former = [.. (good?.Note!.Former ?? []).Concat(held).ExceptBy(plan.Files.Select(f => plan.Places[f.Place].Place), p => p.Place).DistinctBy(p => p.Place)];

            PlaceNote? Today(PlaceNote place) => plan.Places.FirstOrDefault(p => p.Key == place.Key);

            bool Gone(PlaceNote place) => Today(place) is not { State: not PlaceState.Absent } today || today.Place != place.Place && !Moved(place, today);

            // The whole folder was moved, or a setting names another one that has these files too.
            bool Moved(PlaceNote place, PlaceNote today)
            {
                if (disk.RealOf(place.Folder).Equals(today.Folder, StringComparison.OrdinalIgnoreCase)) return true;
                var there = good?.Note!.Files.Where(f => good.Note.Places[f.Place].Place == place.Place).ToArray() ?? [];
                var here = plan.Files.Where(f => f.Key == place.Key).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return there.Length > 0 && there.All(f => here.Contains(f.Path));
            }

            // It was reported, and the game saves somewhere else now. What is just not found is over only after a longer time.
            bool Over(PlaceNote place)
            {
                var times = Reports(place);
                if (times.Length == 0) return false;
                if (!disk.Away(place.Folder) && (Today(place) is { } today ? today.State != PlaceState.Absent : !places.StillPossible(game, place.Key, disk))) return true;
                return times.Length >= WarnTimes && clock.GetUtcNow() - times.Min() >= WarnFor;
            }

            // By a backup in which nothing else was wrong: one more try a moment later is no second time.
            DateTimeOffset[] Reports(PlaceNote place) => [.. versions.TakeWhile(v => v != good).Select(v => v.Note).Where(note => note is { Kind: BackupKind.Automatic or BackupKind.Manual } &&
                note.Problems.All(p => p.Kind == SaveTrouble.Missing) && note.Problems.Any(p => p.Path == place.Folder)).Select(note => note!.Time)];
            if (plan.Files.Length == 0 && kind != BackupKind.BeforeRestore)
            {
                if (good?.Note!.Files.Length > 0 && !problems.Any(p => p.Kind == SaveTrouble.Missing)) problems.Add(new(SaveTrouble.Missing, plan.Title));
                // Nothing found because nothing could be read is no answer, so the backup stays due.
                return new(problems.Any(p => p.Kind == SaveTrouble.Unreadable) ? BackupOutcome.Failed : BackupOutcome.NoSaves, [.. problems]);
            }
            if (changing) problems.Add(new(SaveTrouble.Changing, plan.Title));

            bool inMotion = kind == BackupKind.Snapshot;
            List<SaveFile> files = [];
            List<(string Key, string Path, string Hash)> hashes = [];
            foreach (var file in plan.Files)
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    hashes.Add((file.Key, file.Path, disk.Hash(file.Source, inMotion, stop)));
                    files.Add(file);
                }
                catch (Exception error) when (SaveDisk.Failed(error)) { problems.Add(Trouble(file.Source, error)); }
            }
            var fingerprint = SaveArchive.Fingerprint(hashes);

            if (kind is BackupKind.Automatic or BackupKind.Manual && Known(plan, versions, good, fingerprint, hashes, problems, stop) is { } same)
            {
                // The player wants to keep this state for good, so an automatic backup of it must stay too.
                if (kind == BackupKind.Manual && same.Note!.Kind != BackupKind.Manual && !same.Pinned)
                {
                    shelf.Pin(same, true);
                    same = same with { Pinned = true };
                }
                return new(same.Good ? BackupOutcome.Unchanged : BackupOutcome.Incomplete, [.. problems], same);
            }

            // The same save is not stored again with every press, also when the same thing is missing every time. Only when the last copy, or the
            // last good backup, holds exactly these files and can still be read.
            if (inMotion && new[] { versions.FirstOrDefault(v => v.Note?.Kind == BackupKind.Snapshot), good }
                .FirstOrDefault(v => v is { Note: { } note } && note.Fingerprint == fingerprint && note.Problems.SequenceEqual(problems) && SaveArchive.Whole(disk, v.File, stop)) is { } again)
                return new(again.Note!.Complete ? BackupOutcome.Unchanged : BackupOutcome.Incomplete, [.. problems], again);
            // The only file is held by the game. A copy with nothing in it helps nobody.
            if (inMotion && files.Count == 0) return new(BackupOutcome.Failed, [.. problems], Message: "No file could be read.");

            var folder = shelf.FolderOf(plan.GameId, plan.Part);
            disk.MakeFolder(folder);
            shelf.Sweep(folder);
            long size = files.Sum(f => f.Length);
            var free = disk.Free(folder);
            // A copy during the game must not take the room of the backup after it, which needs as much again.
            if (free < (inMotion ? 2 * size : size) + (kind == BackupKind.Automatic || inMotion ? Math.Max(limits.Reserve, 1 << 20) : 1 << 20)) return new(BackupOutcome.Failed, [.. problems], Message: DriveFull, LowSpace: true);
            bool low = free < Math.Max(limits.LowSpace, 2 * size);

            var target = shelf.NewFile(folder);
            var part = target + ".part";
            try
            {
                var (kept, losses, unseen) = kind is BackupKind.Automatic or BackupKind.Manual ? OnlyOlder(plan, files, versions, good, Moved) : ([], [], []);
                var note = new SaveNote(SaveArchive.Format, plan.GameId, plan.Title, plan.Part, clock.GetLocalNow(), kind, problems.Count == 0,
                    "", plan.Places, [], plan.Unclear, [.. problems], former.Length == 0 ? null : former, kept, plan.Part == SaveParts.Rest || game.OldIds is not { Length: > 0 } ? null : game.OldIds,
                    unseen.Length == 0 ? null : unseen);
                try { note = SaveArchive.Write(disk, part, note, files, inMotion, stop); }
                catch (SaveArchive.SourceFailed) when (attempt < 4) { continue; } // The next hash pass finds and names it.
                catch (SaveArchive.SourceFailed error) { throw new IOException(error.Message, error); }

                // Something wrote while we read: files of two moments do not belong together.
                if (note.Problems.All(p => p.Kind != SaveTrouble.Changing) && (note.Fingerprint != fingerprint || !Same(plan, ask())))
                {
                    // With this set the next one is stored as what it is: incomplete. So it ends, and a mix never counts as complete.
                    changing = attempt >= 3;
                    continue;
                }
                disk.Move(part, target);
                var version = new BackupVersion(target, SaveShelf.NumberOf(Path.GetFileName(target)), note, false);
                foreach (var id in note.Also ?? []) shelf.SetJoined(id, plan.GameId);
                Tidy(plan, version, low, stop);
                return new(note.Complete ? BackupOutcome.Stored : BackupOutcome.Incomplete, note.Problems, version, LowSpace: low, Losses: losses.Length == 0 ? null : losses);
            }
            finally
            {
                try { disk.Delete(part); }
                catch (Exception error) when (SaveDisk.Failed(error)) { } // The next backup sweeps it away.
            }
        }

        static bool Same(SavePlan before, SavePlan? after) => after != null &&
            before.Files.Select(f => (f.Source, f.Length, f.Modified)).SequenceEqual(after.Files.Select(f => (f.Source, f.Length, f.Modified)));
    }

    // The newest backup if it already holds exactly this state. It is read completely first:
    // if it was damaged since, a new one is needed.
    private BackupVersion? Known(SavePlan plan, BackupVersion[] versions, BackupVersion? good, string fingerprint,
        List<(string Key, string Path, string Hash)> hashes, List<SaveProblem> problems, CancellationToken stop)
    {
        if (problems.Count > 0)
            return versions.FirstOrDefault(v => v.Note is { Kind: BackupKind.Automatic }) is { Note.Complete: false } last &&
                last.Note.Fingerprint == fingerprint && last.Note.Problems.SequenceEqual(problems) && SaveArchive.Whole(disk, last.File, stop) ? last : null;
        if (good == null) return null;
        var note = good.Note!;
        // Unassigned files become fewer with every game that is recognised. That alone is no news.
        bool same = note.Fingerprint == fingerprint || plan.Part == SaveParts.Rest &&
            hashes.All(note.Files.Select(f => (note.Places[f.Place].Key, f.Path, f.Sha256)).ToHashSet().Contains);
        return same && SaveArchive.Whole(disk, good.File, stop) ? good : null;
    }

    private void Tidy(SavePlan plan, BackupVersion made, bool low, CancellationToken stop)
    {
        if (made.Note!.Kind == BackupKind.Snapshot)
        {
            try { shelf.CleanSnapshots(plan.GameId, plan.Part); }
            catch (Exception error) when (SaveDisk.Failed(error)) { }
            return;
        }
        // With little space left an older backup is worth more than room.
        // Before a restore nothing goes either: it could be the version that is about to be restored.
        if (low || made.Note!.Kind is not (BackupKind.Automatic or BackupKind.Manual) || made.Note is { Complete: false, Kind: BackupKind.Manual }) return;
        try { shelf.Clean(plan.GameId, plan.Part, made, stop); }
        // Cut off by a start: the backup is made, and the next one cleans up.
        catch (Exception error) when (SaveDisk.Failed(error) || error is OperationCanceledException) { }
    }

    private static SaveProblem Trouble(string path, Exception error) => new(
        error is IOException && (error.HResult & 0xFFFF) is 32 or 33 ? SaveTrouble.Locked : SaveTrouble.Unreadable, path);
}
