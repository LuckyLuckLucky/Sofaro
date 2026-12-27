using System.Globalization;

namespace Sofaro.Application.Saves;

// Restoring. The order is: safety copy, unpack beside the target, check, swap by renaming, check again.
// A journal is written before the first rename. It says for every file what it was and what it shall become, so after
// a cut the disk itself shows what is left to do, forwards or backwards.
public sealed partial class SaveBackups
{
    private const int JournalFormat = 1;

    private sealed class Refusal(RestoreOutcome outcome, string? message = null) : Exception(message ?? "")
    {
        internal RestoreOutcome Outcome => outcome;
    }

    private sealed record Target(SavePlace Place, FileNote File, string Full);
    private sealed record RestorePlan(SaveNote Note, SaveScan Scan, Target[] Write, SaveFile[] Aside, Target[] Shared, string[] Others, string[] Left, SaveProblem[] Problems);

    // What a restore would do, before the player confirms. Refused says why it is not possible, or which answer is missing.
    public RestorePreview Look(SaveGame game, BackupVersion version, CancellationToken stop)
    {
        finder.Forget();
        try
        {
            game = Known(game);
            var plan = Plan(game, version, stop);
            var program = Running(game, helpers: true);
            bool card = plan.Shared.Length > 0 && plan.Write.Length + plan.Aside.Length == 0;
            var due = OtherDue(game, plan, shared: true);
            bool waits = due != null && (card || OtherDue(game, plan, shared: false) != null);
            RestoreOutcome? refused = OpenFor(game) ? RestoreOutcome.RestoreOpen : program != null ? RestoreOutcome.Running
                : waits ? RestoreOutcome.OtherDue
                : !plan.Note.Complete ? RestoreOutcome.NeedsIncomplete
                : card ? RestoreOutcome.NeedsShared : null;
            return new(refused, [.. plan.Write.Select(t => t.Full)], [.. plan.Aside.Select(f => f.Source)], [.. plan.Shared.Select(t => t.Full)],
                plan.Others, plan.Left, plan.Problems, refused == RestoreOutcome.Running ? program : refused == RestoreOutcome.OtherDue ? due!.Value.Title : null)
            { Folder = plan.Shared.Any(t => !SaveNames.FitsAny(t.Place.Shared, t.File.Path)), WaitsFor = due?.Id };
        }
        catch (Refusal refusal) { return new(refusal.Outcome, [], [], [], [], [], [], refusal.Message); }
        catch (OperationCanceledException) { return new(RestoreOutcome.Stopped, [], [], [], [], [], []); }
        catch (InvalidDataException) { return new(RestoreOutcome.Damaged, [], [], [], [], [], []); }
        catch (UnclearPlaceException error) when (error.Away) { return new(RestoreOutcome.DriveAway, [], [], [], [], [], []); }
        catch (Exception error) when (SaveDisk.Failed(error)) { return new(RestoreOutcome.Failed, [], [], [], [], [], []); }
    }

    // Undoing a restore is restoring its Safety version.
    public RestoreResult Restore(SaveGame game, BackupVersion version, RestoreChoice choice, CancellationToken stop) => Careful(stop, () =>
    {
        game = Known(game);
        if (OpenFor(game)) throw new Refusal(RestoreOutcome.RestoreOpen);
        if (Running(game, helpers: true) is { } program) throw new Refusal(RestoreOutcome.Running, program);
        var plan = Plan(game, version, stop);
        if (OtherDue(game, plan, choice.Shared) is { } due) throw new Refusal(RestoreOutcome.OtherDue, due.Title);
        if (!plan.Note.Complete && !choice.Incomplete) throw new Refusal(RestoreOutcome.NeedsIncomplete);
        if (plan.Shared.Length > 0 && !choice.Shared && plan.Write.Length + plan.Aside.Length == 0) throw new Refusal(RestoreOutcome.NeedsShared);

        Target[] write = choice.Shared ? [.. plan.Write, .. plan.Shared] : plan.Write;
        string[] left = choice.Shared ? plan.Left : [.. plan.Left, .. plan.Shared.Select(t => t.Full)];
        write = [.. write.Where(Differs)];
        bool differs = !choice.Shared && plan.Shared.Any(Differs);
        if (write.Length + plan.Aside.Length == 0) return new(RestoreOutcome.NothingToDo, Left: left) { Differs = differs };
        Room(plan, write);

        // Exactly the files that will change, and everything else of this game.
        var safety = Safety(game, plan, write, stop);
        var saved = safety.Note!.Files.ToDictionary(f => Path.GetFullPath(SaveFinder.Full(PlaceOf(plan.Scan, safety.Note, f), f.Path)), StringComparer.OrdinalIgnoreCase);
        List<RestoreItem> items = [];
        foreach (var target in write) items.Add(Item(target.Place, target.File.Path, target.Full, target.File, plan.Shared.Contains(target) ? SaveOwner.Shared : target.File.Owner));
        foreach (var file in plan.Aside) items.Add(Item(plan.Scan.Places[file.Place], file.Path, file.Source, null, file.Owner));

        var journal = new RestoreJournal(JournalFormat, Guid.NewGuid().ToString("N"), game.Id, game.Title, clock.GetLocalNow(),
            Path.GetRelativePath(shelf.Root, version.File), Path.GetRelativePath(shelf.Root, safety.File), KeptUnder(game, plan.Note), plan.Note.Part, false, [.. items], NotThere(items.Select(i => i.Root)));
        shelf.SetJournal(journal);
        try
        {
            Stage(journal, stop);
            if (Running(game, helpers: true) is { } late) throw new Refusal(RestoreOutcome.Running, late);
            foreach (var item in items)
                if (Live(item) != item.Old) throw new Refusal(RestoreOutcome.Changed);
        }
        catch (Exception error) when (error is Refusal or OperationCanceledException or InvalidDataException || SaveDisk.Failed(error))
        {
            // Nothing was renamed yet, so the new files are only copies from the backup.
            Close(journal, untouched: true);
            if (SaveDisk.Full(error)) throw new Refusal(RestoreOutcome.NoSpace);
            throw;
        }
        try { Settle(journal, forwards: true); }
        catch (Exception error) when (error is InvalidDataException || SaveDisk.Failed(error))
        {
            try { Settle(journal, forwards: false); }
            catch (Exception again) when (again is InvalidDataException || SaveDisk.Failed(again))
            {
                return new(RestoreOutcome.Interrupted, again.Message, safety);
            }
            return new(RestoreOutcome.Failed, error.Message, safety) { Second = Close(journal) };
        }
        return new(RestoreOutcome.Restored, Safety: safety, Left: left) { Differs = differs, Second = Close(journal) };

        bool Differs(Target t) => disk.Find(t.Full) is not { Folder: false } live || live.Length != t.File.Length || disk.Hash(t.Full) != t.File.Sha256;

        RestoreItem Item(SavePlace place, string path, string full, FileNote? news, SaveOwner owner)
        {
            var old = saved.GetValueOrDefault(full);
            // Without a checked copy nothing is touched.
            if (old == null && disk.Find(full) is { Folder: false }) throw new Refusal(RestoreOutcome.NoSafetyCopy, full);
            return new(place.Key, place.Folder, path, news?.Sha256, old?.Sha256, news == null ? null : SaveArchive.Entry(news.Place, news.Path),
                old == null ? null : SaveArchive.Entry(old.Place, old.Path), news?.Modified ?? default, news?.ReadOnly ?? false, old?.Modified ?? default, old?.ReadOnly ?? false, owner);
        }
    });

    // Another game of the library by its id, to know where it saves. SaveCare gives it.
    internal Func<string, SaveGame?>? Find { get; set; }

    // Another game was played in a folder that this restore changes, and nothing of that is in a backup yet. Then nobody can say which
    // files are its own. Shared: files of several games go back too, so for them this counts in an emulator as well.
    private (string Id, string Title)? OtherDue(SaveGame game, RestorePlan plan, bool shared)
    {
        string[] folders = [.. plan.Write.Select(t => t.Place).Concat(plan.Aside.Select(f => plan.Scan.Places[f.Place])).Where(p => p.Unit == 0)
            .Concat(shared ? plan.Shared.Select(t => t.Place) : []).Select(p => p.Folder).Distinct(StringComparer.OrdinalIgnoreCase)];
        if (folders.Length == 0) return null;
        foreach (var due in shelf.Due().Where(due => due.Sessions.Length > 0 && !game.Ids.Contains(due.GameId)))
        {
            // Not in the library now: nobody would ever make that backup. What its older ones claim still counts.
            if (Find?.Invoke(due.GameId) is not { } other || game.Ids.Contains(other.Id)) continue;
            string[] its;
            try { its = [.. finder.Places(Known(other), CancellationToken.None).Places.Select(p => p.Folder)]; }
            catch (Exception error) when (SaveDisk.Failed(error)) { continue; } // It saves on a drive that is away.
            if (!its.Any(folder => folders.Any(f => f.Equals(folder, StringComparison.OrdinalIgnoreCase) || SaveNames.Below(f, folder) || SaveNames.Below(folder, f)))) continue;
            // One that was stored after it, but is not complete, says enough.
            var made = shelf.Versions(other.Ids, SaveParts.Saves);
            if (made.Any(v => v.Note is { Kind: BackupKind.Automatic } note && note.Time > due.Sessions[^1].Ended)) continue;
            // So does one that found nothing new and could not read the same files as before. They can stay locked for ever.
            if (shelf.Status(other.Id) is { Outcome: BackupOutcome.Incomplete } status && status.Checked > due.Sessions[^1].Ended && made.Any(v => v.Note is { Kind: BackupKind.Automatic })) continue;
            return (other.Id, other.Title);
        }
        return null;
    }

    // Restores that were cut off. Ask at every start: until it is finished or undone, the game must not start.
    public OpenRestore[] Open()
    {
        try
        {
            using var held = shelf.Enter(_ => false);
            List<OpenRestore> open = [];
            foreach (var (id, journal) in shelf.Journals())
            {
                if (Unfinished(id, journal)) open.Add(new(id, journal?.GameId ?? "", journal?.Title ?? "", journal?.Time ?? default));
                else if (held != null) Close(journal!); // Only the tidying up was missing.
            }
            return [.. open];
        }
        catch (Exception error) when (SaveDisk.Failed(error)) { return [new("", "", "", default)]; }
    }

    private static bool Unfinished(string id, RestoreJournal? journal) => journal is not { Done: true } || !Valid(id, journal);

    // A journal is only a file, so its names are checked like those of a backup.
    private static bool Valid(string id, RestoreJournal journal) => journal.Format == JournalFormat && journal.Id == id && Guid.TryParseExact(id, "N", out _) &&
        (journal.Part is SaveParts.Saves or SaveParts.Mods or SaveParts.Rest) &&
        journal.Items.All(i => i != null && SaveNames.Safe(i.Path) && Path.IsPathFullyQualified(i.Root)) &&
        SaveNames.Safe(journal.Version.Replace('\\', '/')) && SaveNames.Safe(journal.Safety.Replace('\\', '/'));

    public RestoreResult Finish(SaveGame game, string id, CancellationToken stop) => Continue(game, id, true, stop);

    public RestoreResult Undo(SaveGame game, string id, CancellationToken stop) => Continue(game, id, false, stop);

    // The last way out when a restore can neither be finished nor undone. Nothing is deleted: the note gets another
    // name, and the files stay in the work folder beside the saves and in the backups.
    public bool GiveUp(string id) => Asked(() =>
    {
        using var held = shelf.Enter(_ => false);
        if (held == null || shelf.Journals().FirstOrDefault(j => j.Id == id) is not (not null, var journal)) return null;
        // What somebody else wrote meanwhile lies only in the work folder. Nobody looks there again.
        try { if (journal != null && Valid(id, journal)) KeepOthers(journal); }
        catch (Exception error) when (SaveDisk.Failed(error) || error is InvalidDataException or SaveArchive.SourceFailed) { }
        shelf.LeaveJournal(id);
        return "done";
    }) != null;

    private RestoreResult Continue(SaveGame game, string id, bool forwards, CancellationToken stop) => Careful(stop, () =>
    {
        game = Known(game);
        var journal = shelf.Journals().FirstOrDefault(j => j.Id == id).Value ?? throw new Refusal(RestoreOutcome.Damaged);
        if (!game.Ids.Contains(journal.GameId)) throw new Refusal(RestoreOutcome.OtherGame);
        if (Running(game, helpers: true) is { } program) throw new Refusal(RestoreOutcome.Running, program);
        if (!Valid(id, journal)) throw new Refusal(RestoreOutcome.Damaged);
        if (journal.Items.Any(i => disk.Away(i.Root))) throw new Refusal(RestoreOutcome.DriveAway);
        // It may lead nowhere but into the save folders of this game.
        var folders = Folders(game, journal, stop);
        if (journal.Items.Any(i => !folders.Contains(i.Root))) throw new Refusal(RestoreOutcome.PlaceUnknown);
        Installed(game, journal.Items.Select(i => (i.Key, i.Root)));
        try { Settle(journal, forwards); }
        catch (Exception error) when (error is InvalidDataException || SaveDisk.Failed(error)) { return new(RestoreOutcome.Interrupted, error.Message); }
        bool second = Close(journal);
        return new(forwards ? RestoreOutcome.Restored : RestoreOutcome.Undone,
            Safety: shelf.Versions(game.Ids, SaveParts.Saves).FirstOrDefault(v => v.File == Path.Combine(shelf.Root, journal.Safety)),
            Shared: journal.Items.Any(i => i.Owner == SaveOwner.Shared)) { Second = second };
    });

    private RestoreResult Careful(CancellationToken stop, Func<RestoreResult> work)
    {
        finder.Forget();
        try
        {
            using var held = shelf.Enter(time => pause(time, stop));
            if (held != null) return work();
            stop.ThrowIfCancellationRequested();
            return new(RestoreOutcome.Busy);
        }
        catch (Refusal refusal) { return new(refusal.Outcome, refusal.Message); }
        catch (OperationCanceledException) { return new(RestoreOutcome.Stopped); }
        catch (InvalidDataException error) { return new(RestoreOutcome.Damaged, error.Message); }
        catch (UnclearPlaceException error) when (error.Away) { return new(RestoreOutcome.DriveAway, error.Message); }
        catch (Exception error) when (SaveDisk.Failed(error)) { return new(RestoreOutcome.Failed, error.Message); }
    }

    // A damaged note counts for every game, because nobody knows which one it is about.
    // Another game counts too when it saves in the same folder.
    private bool OpenFor(SaveGame game) => Blocking(game) != null;

    // The cut-off restore that stands in the way of this game. GameId is empty when its note is damaged. For the screen: an own
    // one is finished or taken back there, one of another game at that game.
    public OpenRestore? Cut(SaveGame game) => Asked(() => Blocking(game = Asked(() => Known(game)) ?? game, guess: true) is var (id, journal)
        ? new OpenRestore(id, journal?.GameId ?? "", journal?.Title ?? "", journal?.Time ?? default, Away: journal != null && DriveAway(game, journal)) : null);

    // Guess: while a drive is away nobody can say where the game saves. Then the emulator counts, as it does for the start.
    private (string Id, RestoreJournal? Journal)? Blocking(SaveGame game, bool guess = false)
    {
        var open = shelf.Journals().Where(j => Unfinished(j.Id, j.Value)).ToArray();
        // The own one first: only that one can be ended here. For it, and for a damaged one, no folder has to be known.
        // A damaged one comes last, or it would hide one that surely stands in the way.
        foreach (var own in open.Where(j => j.Value != null && game.Ids.Contains(j.Value.GameId))) return own;
        (string, RestoreJournal?)? damaged = open.Where(j => j.Value is null or { GameId: "" }).Select(j => ((string, RestoreJournal?)?)j).FirstOrDefault();
        foreach (var other in open.Where(j => j.Value is { GameId: not "" } && Meets(j.Value))) return other;
        return damaged;

        bool Meets(RestoreJournal journal)
        {
            // One can also save in a folder inside the folder of the other.
            try { return Folders(game, journal, CancellationToken.None) is var folders && journal.Items.Any(i => i != null && (folders.Contains(i.Root) || folders.Any(f => SaveNames.Below(f, Full(i))))); }
            catch (Exception error) when ((guess || damaged != null) && SaveDisk.Failed(error))
            {
                return places.Emulator(game) is { } emulator && journal.Items.Any(i => i != null && i.Key.StartsWith($"emulator/{emulator}/", StringComparison.Ordinal));
            }
        }
    }

    // Finishing and taking back ask for all folders of the game, so one missing drive is enough.
    private bool DriveAway(SaveGame game, RestoreJournal journal)
    {
        if (journal.Items.Any(i => i != null && disk.Away(i.Root))) return true;
        try { Folders(game, journal, CancellationToken.None); }
        catch (Exception error) when (SaveDisk.Failed(error)) { return error is UnclearPlaceException { Away: true }; }
        return false;
    }

    // The save folders of the game, also one that this restore was about to make.
    private HashSet<string> Folders(SaveGame game, RestoreJournal journal, CancellationToken stop) =>
        finder.Places(game, stop, journal.Items.Where(i => i != null).Select(i => (i.Key, i.Root)).Distinct()).Places.Select(p => p.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // A save is put back into a game, never beside nothing: that would look like an installation.
    // The same for an emulator that keeps its saves beside itself.
    private void Installed(SaveGame game, IEnumerable<(string Key, string Folder)> places)
    {
        var program = Path.GetDirectoryName(game.Program);
        foreach (var (key, folder) in places)
            if (SavePlaces.InsideGame(key) && disk.Find(game.Folder) is not { Folder: true } ||
                key.StartsWith("emulator/", StringComparison.Ordinal) && program is { Length: > 0 } && SaveNames.Below(disk.RealOf(program), folder) && disk.Find(program) is not { Folder: true })
                throw new Refusal(RestoreOutcome.GameGone);
    }

    // These folders and the ones above them, as far as they do not exist. The deepest first.
    private string[] NotThere(IEnumerable<string> folders)
    {
        var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
            for (var at = folder; at != null && disk.Find(at) == null && made.Add(at); at = Path.GetDirectoryName(at)) { }
        return [.. made.OrderByDescending(folder => folder.Length)];
    }

    private RestorePlan Plan(SaveGame game, BackupVersion version, CancellationToken stop)
    {
        var note = SaveArchive.Check(disk, version.File, stop);
        if (!IsOf(game, note)) throw new Refusal(RestoreOutcome.OtherGame);
        var scan = finder.Scan(game, shelf.Claims(game, strict: true), [], clock.GetUtcNow(), stop);
        // Nobody knows what lies there now, so there could be no copy of it either.
        if (scan.Problems.Any(p => p.Problem.Detail == SaveProblem.NoDrive)) throw new Refusal(RestoreOutcome.DriveAway);
        List<Target> write = [], shared = [];
        List<string> left = [];
        var others = new SortedSet<string>(StringComparer.CurrentCulture);
        foreach (var file in note.Files)
        {
            // Where it goes is decided by what Sofaro knows today, never by the backup.
            var place = scan.Places.FirstOrDefault(p => p.Key == note.Places[file.Place].Key && p.Part == (note.Part == SaveParts.Mods ? SaveParts.Mods : SaveParts.Saves))
                ?? throw new Refusal(RestoreOutcome.PlaceUnknown, note.Places[file.Place].Folder);
            var target = new Target(place, file, SaveFinder.Full(place, file.Path));
            var owner = scan.Owners.Owner(place, file.Path);
            if (note.Part == SaveParts.Rest)
            {
                // Meanwhile it was found to belong to a game, so it is restored with that one.
                if (owner == SaveOwner.Unclear && scan.Owners.OtherGames(place, file.Path).Length == 0) write.Add(target);
                else left.Add(target.Full);
            }
            // Unclear: another game uses the folder too, and nothing proves whose file this is, or was.
            else if (owner != SaveOwner.Game || file.Owner != SaveOwner.Game)
            {
                shared.Add(target);
                others.UnionWith(scan.Owners.OtherGames(place, file.Path));
            }
            else write.Add(target);
        }
        Installed(game, write.Concat(shared).Select(t => (t.Place.Key, t.Place.Folder)));
        // After a change of settings two places of the backup can be one folder today. One file cannot become both.
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in write.Concat(shared))
            if (!targets.Add(target.Full)) throw new Refusal(RestoreOutcome.PlaceUnknown, target.Full);
        // Newer files of this game would mix with the old ones. Only in folders this backup has seen completely.
        List<SaveFile> aside = [];
        if (note.Part != SaveParts.Rest)
        {
            var inside = note.Files.Select(f => (note.Places[f.Place].Key, f.Path.ToUpperInvariant())).ToHashSet();
            var seen = note.Places.Where(p => p.State is PlaceState.Read or PlaceState.Absent or PlaceState.Partial).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            // It lay there back then as well, only nobody knew that it belongs to this game.
            var unclear = note.Unclear.Select(u => u.Split('/', 2)).Where(u => u.Length == 2 && int.TryParse(u[0], out int i) && i >= 0 && i < note.Places.Length)
                .Select(u => (note.Places[int.Parse(u[0])].Key, u[1].ToUpperInvariant())).ToHashSet();
            foreach (var file in scan.Files.Where(f => f.Owner != SaveOwner.Unclear && scan.Places[f.Place].Part == note.Part && !targets.Contains(f.Source) && !inside.Contains((f.Key, f.Path.ToUpperInvariant()))))
                if (file.Owner == SaveOwner.Game && note.Kind != BackupKind.Conflict && Whole(note) && seen.Contains(file.Key) &&
                    !unclear.Contains((file.Key, SaveNames.Unit(file.Path, scan.Places[file.Place].Unit).ToUpperInvariant()))) aside.Add(file);
                else left.Add(file.Source);
            // In a folder that another game uses too nobody knows whose these are. One of them can be its newest save.
            left.AddRange(scan.Files.Where(f => f.Owner == SaveOwner.Unclear && scan.Places[f.Place] is { Unit: 0 } place && place.Part == note.Part && !targets.Contains(f.Source)).Select(f => f.Source));
        }
        // Nobody knows whose these are. They stay, named by what together is one save.
        if (note.Part == SaveParts.Saves)
            left.AddRange(scan.Files.Where(f => f.Owner == SaveOwner.Unclear && scan.Places[f.Place] is { Rest: true } place && scan.Owners.OtherGames(place, f.Path).Length == 0)
                .Select(f => SaveFinder.Full(scan.Places[f.Place], SaveNames.Unit(f.Path, scan.Places[f.Place].Unit))).Distinct(StringComparer.OrdinalIgnoreCase));
        // A folder that cannot be looked into can hold anything.
        foreach (var index in write.Concat(shared).Select(t => Array.IndexOf(scan.Places, t.Place)).Concat(aside.Select(f => f.Place)).Distinct())
            if (scan.Notes[index].State == PlaceState.Unreadable) throw new Refusal(RestoreOutcome.Failed, scan.Notes[index].Folder);
        left.AddRange(scan.Problems.Where(p => p.Problem.Kind is SaveTrouble.Link or SaveTrouble.BadName).Select(p => p.Problem.Path));
        return new(note, scan, [.. write], [.. aside], [.. shared], [.. others], [.. left], note.Problems);
    }

    // A second version that a restore found holds one file and says nothing about the others, so it never takes any of them out.
    // Links and impossible names are named and never touched. Apart from them such a backup knows every file.
    private static bool Whole(SaveNote note) => note.Problems.All(p => p.Kind is SaveTrouble.Link or SaveTrouble.BadName or SaveTrouble.Tool);

    private static SavePlace PlaceOf(SaveScan scan, SaveNote note, FileNote file) => scan.Places.First(p => p.Key == note.Places[file.Place].Key);

    // The copy of what is there now belongs to the game whose save changes, also when the backup lies at another one.
    private string KeptUnder(SaveGame game, SaveNote note) => Ids(game, note.Part).Contains(note.GameId) ? note.GameId : game.Id;

    private BackupVersion Safety(SaveGame game, RestorePlan plan, Target[] write, CancellationToken stop)
    {
        var rest = plan.Note.Part == SaveParts.Rest;
        SavePlan Current()
        {
            // No limit on the size here: what is about to change must be safe.
            var now = finder.Scan(game, shelf.Claims(game, strict: true), [], clock.GetUtcNow(), stop);
            var files = now.Files.Where(f => now.Places[f.Place].Part == plan.Note.Part && f.Owner != SaveOwner.Unclear).ToList();
            var known = files.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var target in write.Where(t => !known.Contains(t.Full)))
                if (disk.Find(target.Full) is { Folder: false } live)
                {
                    if (live.Link) throw new Refusal(RestoreOutcome.PlaceUnknown, target.Full);
                    files.Add(new(Array.IndexOf(now.Places, now.Places.First(p => p.Key == target.Place.Key)), target.Place.Key, target.File.Path, target.Full,
                        live.Length, live.Modified, live.ReadOnly, rest ? SaveOwner.Unclear : target.File.Owner));
                }
            return new(KeptUnder(game, plan.Note), rest ? plan.Note.Title : game.Title, plan.Note.Part, now.Notes, [.. files], SaveFinder.Unclear(now), [.. now.Problems.Select(p => p.Problem)]);
        }
        var result = Store(Current, game, BackupKind.BeforeRestore, false, stop);
        // One file that could not be read now would be missing when the player wants to go back.
        if (result.Version is { } made && !Whole(made.Note!)) throw new Refusal(RestoreOutcome.NoSafetyCopy, made.Note!.Problems[0].Text);
        return result.Version ?? throw new Refusal(result.LowSpace ? RestoreOutcome.NoSpace : RestoreOutcome.NoSafetyCopy, result.Message);
    }

    // Old and new files lie side by side for a moment, and the safety copy comes on top, on the drive of the backups. Both are counted
    // together when that is the same one. By its letter: a drive that hangs in a folder counts as the one around it.
    private void Room(RestorePlan plan, Target[] write)
    {
        var copied = plan.Scan.Files.Where(f => plan.Scan.Places[f.Place].Part == plan.Note.Part && f.Owner != SaveOwner.Unclear).ToDictionary(f => f.Source, f => f.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var target in write)
            if (!copied.ContainsKey(target.Full) && disk.Find(target.Full) is { Folder: false } live) copied[target.Full] = live.Length;
        const int notes = 4 << 10; // What the backup and the note of the restore write down about one file, at most.
        IEnumerable<(string Folder, long Bytes)> needs = [(disk.RealOf(shelf.Root), copied.Sum(f => f.Value + notes) + write.Length * notes), .. write.Select(t => (t.Place.Folder, t.File.Length))];
        foreach (var drive in needs.GroupBy(n => Path.GetPathRoot(n.Folder), StringComparer.OrdinalIgnoreCase))
            if (disk.Free(drive.First().Folder) < drive.Sum(n => n.Bytes) + (1 << 20)) throw new Refusal(RestoreOutcome.NoSpace, drive.Key);
    }

    // Inside the save folder, so every rename stays on one drive.
    private static string Work(RestoreJournal journal, RestoreItem item) => Path.Combine(item.Root, SaveNames.Work + journal.Id);

    private const string Other = "other";

    private static string Held(RestoreJournal journal, int index, string kind) =>
        Path.Combine(Work(journal, journal.Items[index]), FormattableString.Invariant($"{index}.{kind}"));

    private static string Full(RestoreItem item) => Path.Combine(item.Root, item.Path.Replace('/', Path.DirectorySeparatorChar));

    // The hash of the file that is there now, null when there is none.
    private string? Live(RestoreItem item) => disk.Find(Full(item)) switch
    {
        null or { Folder: true, Link: false } => null,
        { Link: true } => throw new IOException($"{Full(item)} leads to another place"),
        _ => disk.Hash(Full(item))
    };

    private void Stage(RestoreJournal journal, CancellationToken stop)
    {
        for (int i = 0; i < journal.Items.Length; i++)
        {
            stop.ThrowIfCancellationRequested();
            var item = journal.Items[i];
            NoLinks(item);
            disk.MakeFolder(Work(journal, item));
            if (item.New != null) Unpack(journal, i, forwards: true);
        }
    }

    private void Unpack(RestoreJournal journal, int index, bool forwards)
    {
        var item = journal.Items[index];
        var target = Held(journal, index, forwards ? "new" : "old");
        disk.Delete(target);
        SaveArchive.Extract(disk, Path.Combine(shelf.Root, forwards ? journal.Version : journal.Safety),
            forwards ? item.NewEntry! : item.OldEntry!, forwards ? item.New! : item.Old!, target);
        disk.Mark(target, forwards ? item.Modified : item.OldModified, forwards ? item.ReadOnly : item.OldReadOnly);
    }

    // No part of the way to a file may be a link, or the file would land somewhere else.
    private void NoLinks(RestoreItem item)
    {
        var path = item.Root;
        foreach (var part in item.Path.Split('/'))
        {
            if (disk.Find(path) is not { } entry) return;
            if (entry.Link) throw new IOException($"{path} leads to another place");
            path = Path.Combine(path, part);
        }
    }

    // Brings every file to its new or its old state, whatever state it is in now. It can be repeated after any cut.
    private void Settle(RestoreJournal journal, bool forwards)
    {
        List<int> missing = [];
        for (int i = 0; i < journal.Items.Length; i++)
        {
            var item = journal.Items[i];
            NoLinks(item);
            var wanted = forwards ? item.New : item.Old;
            var live = Live(item);
            if (live == wanted) continue;
            if (wanted != null) missing.Add(i);
            if (live == null) continue;
            disk.MakeFolder(Work(journal, item));
            // A sync program can swap the file between the look at it and the rename. So under its new name it counts as unknown
            // until it was read once more. "Old" and "new" are only what lies in a backup, everything else is kept.
            var held = Held(journal, i, Other);
            for (int n = 1; disk.Find(held) != null; n++) held = Held(journal, i, FormattableString.Invariant($"{Other}{n}"));
            disk.Move(Full(item), held);
            if (disk.Hash(held) is var taken && taken != item.New && taken != item.Old) continue;
            var known = Held(journal, i, taken == item.New ? "new" : "old");
            disk.Delete(known); // At most an equal copy, or half of one.
            disk.Move(held, known);
        }
        foreach (int i in missing)
        {
            var item = journal.Items[i];
            var held = Held(journal, i, forwards ? "new" : "old");
            disk.MakeFolder(Work(journal, item));
            if (!disk.Has(held) || disk.Hash(held) != (forwards ? item.New : item.Old)) Unpack(journal, i, forwards);
            if (disk.Find(Full(item)) is { Folder: true, Link: false }) disk.DeleteFolder(Full(item)); // Only if it is empty.
            disk.MakeFolder(Path.GetDirectoryName(Full(item))!);
            disk.Move(held, Full(item));
        }
        foreach (var item in journal.Items)
            if (Live(item) != (forwards ? item.New : item.Old)) throw new IOException($"{Full(item)} is not as it should be");
    }

    // Everything is in place. If this is cut off, the next start goes on with it, and nobody has to be asked.
    // Untouched: no file was renamed yet, so a save folder that is not there was never made.
    // True when something else wrote a save meanwhile, which is kept as a second version.
    private bool Close(RestoreJournal journal, bool untouched = false)
    {
        bool second = false;
        try { second = Others(journal).Any(); }
        catch (Exception error) when (SaveDisk.Failed(error)) { }
        // A virus scanner may hold a file for a moment. Without the note the player would be asked for nothing.
        for (int attempt = 0; !TryClose(journal, untouched) && ++attempt < 3; ) pause(TimeSpan.FromMilliseconds(200), CancellationToken.None);
        return second;
    }

    private bool TryClose(RestoreJournal journal, bool untouched)
    {
        try
        {
            try { if (!journal.Done) shelf.SetJournal(journal with { Done = true }); }
            // No room even for that. Another name says the same.
            catch (IOException error) when (SaveDisk.Full(error)) { shelf.EndJournal(journal.Id); }
            // With the drive gone nobody knows what still lies there. The next start tries again.
            // A folder that this restore had made can be gone again: the try before this one did it, and only the note was still held.
            if (journal.Items.Any(item => disk.Away(item.Root) || !untouched && disk.Find(item.Root) == null && journal.Made?.Contains(item.Root, StringComparer.OrdinalIgnoreCase) != true)) return false;
            KeepOthers(journal);
            foreach (var group in journal.Items.Select((item, index) => (item, index)).GroupBy(x => Work(journal, x.item), StringComparer.OrdinalIgnoreCase))
            {
                if (disk.Find(group.Key) is not { Folder: true, Link: false }) continue;
                foreach (var entry in disk.List(group.Key).Where(e => e is { Folder: false, Link: false })) disk.Delete(Path.Combine(group.Key, entry.Name));
                disk.DeleteFolder(group.Key);
            }
            // A note is only a file: nothing goes that is no save folder of it or lies above one, and nothing that holds anything.
            foreach (var made in journal.Made ?? [])
                if (journal.Items.Any(i => i.Root.Equals(made, StringComparison.OrdinalIgnoreCase) || SaveNames.Below(made, i.Root)) && disk.Find(made) is { Folder: true, Link: false } && disk.List(made).Length == 0)
                    disk.DeleteFolder(made);
            // It can have gone away in between, and then a folder that was not found is still there.
            if (journal.Items.Any(item => disk.Away(item.Root))) return false;
            shelf.ClearJournal(journal.Id);
            return true;
        }
        // A file that is held right now is tried again at the next start. It never stands in the way of the game or of other backups.
        catch (Exception error) when (SaveDisk.Failed(error) || error is InvalidDataException or SaveArchive.SourceFailed) { return false; }
    }

    // Files that were neither old nor new are a version of their own. They become a backup before their copy goes.
    private void KeepOthers(RestoreJournal journal)
    {
        // The try before this one can have stored it, and only its file was still held.
        if (Others(journal).ToArray() is { Length: > 0 } found)
        {
            var stored = shelf.Versions([journal.BackupId], journal.Part).Where(v => v.Note?.Kind == BackupKind.Conflict).ToArray();
            foreach (var (i, held, _) in found)
            {
                var hash = disk.Hash(held);
                if (stored.Any(v => v.Note!.Files.Any(f => f.Sha256 == hash && f.Path == journal.Items[i].Path && v.Note.Places[f.Place].Place == (journal.Items[i].Key, journal.Items[i].Root.ToUpperInvariant())) && SaveArchive.Whole(disk, v.File, CancellationToken.None)))
                    disk.Delete(held);
            }
        }
        // Several versions of one file need a backup each.
        var others = Others(journal).GroupBy(o => o.Index).Select(g => g.ToArray()).ToArray();
        for (int n = 0; others.Any(o => o.Length > n); n++)
        {
            List<SaveFile> files = [];
            List<PlaceNote> notes = [];
            foreach (var (i, held, entry) in others.Where(o => o.Length > n).Select(o => o[n]))
            {
                var item = journal.Items[i];
                var place = notes.FindIndex(p => p.Key == item.Key);
                if (place < 0)
                {
                    place = notes.Count;
                    notes.Add(new(item.Key, item.Root, "found during a restore", PlaceState.Partial));
                }
                files.Add(new(place, notes[place].Key, item.Path, held, entry.Length, entry.Modified, entry.ReadOnly, item.Owner));
            }
            var folder = shelf.FolderOf(journal.BackupId, journal.Part);
            disk.MakeFolder(folder);
            var target = shelf.NewFile(folder);
            try
            {
                SaveArchive.Write(disk, target + ".part", new(SaveArchive.Format, journal.BackupId, journal.Title, journal.Part, clock.GetLocalNow(),
                    BackupKind.Conflict, false, "", [.. notes], [], [], []), files, false, CancellationToken.None);
                disk.Move(target + ".part", target);
            }
            // Or every try would leave another half one on a drive that is full already.
            finally
            {
                try { disk.Delete(target + ".part"); }
                catch (Exception error) when (SaveDisk.Failed(error)) { }
            }
            // Or the next try, when something after this fails, would keep them once more.
            foreach (var file in files) disk.Delete(file.Source);
        }
    }

    // What was taken out of its place and is neither the old nor the new file. After a cut it can be one of the two under this name.
    // The version before this one did not look again after the rename, so in its notes the other names prove nothing either.
    private IEnumerable<(int Index, string Held, DiskEntry Entry)> Others(RestoreJournal journal)
    {
        foreach (var work in journal.Items.Select(item => Work(journal, item)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (disk.Find(work) is not { Folder: true, Link: false }) continue;
            foreach (var entry in disk.List(work).Where(e => e is { Folder: false, Link: false }).OrderBy(e => e.Name.Length).ThenBy(e => e.Name, StringComparer.Ordinal))
            {
                if (entry.Name.Split('.') is not [var number, var kind] || !kind.StartsWith(Other, StringComparison.Ordinal) && !(journal.Made == null && kind is "old" or "new") || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int i) || i >= journal.Items.Length) continue;
                var held = Path.Combine(work, entry.Name);
                if (disk.Hash(held) is var hash && hash != journal.Items[i].New && hash != journal.Items[i].Old) yield return (i, held, entry);
            }
        }
    }
}
