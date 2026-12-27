namespace Sofaro.Application.Saves;

// What only older backups have. The new backup names it, so the clean-up knows without guessing which old one still counts.
public sealed partial class SaveBackups
{
    // A few bytes less are no news. Such small files are settings.
    private const long SmallFile = 1 << 10;

    // Stored are the files that go into the new backup. Moved: a place of an older backup that is another folder now, with these files in it.
    private (KeptFile[] Kept, SaveLoss[] Losses, string[] Unseen) OnlyOlder(SavePlan plan, List<SaveFile> stored, BackupVersion[] versions, BackupVersion? good, Func<PlaceNote, PlaceNote, bool> moved)
    {
        // What a mod leaves behind can be fetched again, and it is large.
        if (plan.Part == SaveParts.Mods || versions.FirstOrDefault(v => v.Note is { Kind: BackupKind.Automatic or BackupKind.Manual }) is not { } last) return ([], [], [.. versions.Where(Held).Select(Name)]);
        Dictionary<(string, string, string), KeptFile> older = [];
        void Add(IEnumerable<KeptFile> files) { foreach (var file in files) older.TryAdd(file.Id, file); }
        Add(FilesOf(last.Note!));
        Add(last.Note!.Kept ?? []);
        // Made by a Sofaro that did not name them yet.
        if (last.Note.Kept == null && good != null) Add(FilesOf(good.Note!));
        // Newer than the last one, or passed over by it: nobody has named yet what only they have. The numbers begin anew in the folder of each id.
        var passed = versions.Where(v => (last.Note.Unseen ?? []).Contains(Name(v), StringComparer.OrdinalIgnoreCase) || Held(v) &&
            (v.Number > last.Number || !Path.GetDirectoryName(v.File)!.Equals(Path.GetDirectoryName(last.File), StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (var version in passed.Where(v => v.Note != null))
        {
            Add(FilesOf(version.Note!));
            Add(version.Note!.Kept ?? []);
        }
        string[] unseen = [.. passed.Where(Held).Select(Name)];

        var here = stored.Select(f => (f.Key, f.Path.ToUpperInvariant())).ToHashSet();
        List<KeptFile> kept = [], vanished = [];
        foreach (var file in older.Values)
        {
            var place = new PlaceNote(file.Key, file.Folder, "", PlaceState.Read);
            var today = plan.Places.FirstOrDefault(p => p.Key == file.Key);
            if (today == null || today.Place != place.Place && !moved(place, today)) kept.Add(file);
            else if (here.Contains((file.Key, file.Path.ToUpperInvariant())))
            {
                // The game has another folder now, and nobody compares the files of two folders: the old one can be the large save.
                if (today.Place != place.Place) kept.Add(file);
            }
            else if (file.Gone || today.State is PlaceState.Absent or PlaceState.Unreadable) kept.Add(file);
            else if (OnTheDisk(Path.Combine(today.Folder, file.Path)) is not false and var there)
            {
                // Files of no known game become fewer with every game that is recognised. That one has them then.
                if (there == null || plan.Part != SaveParts.Rest || plan.Files.Any(f => f.Key == file.Key && f.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase))) kept.Add(file);
            }
            else vanished.Add(file);
        }

        // A game that numbers its files throws the oldest one away for every new one. Those are no loss, and they would keep every backup.
        var names = older.Values.Select(f => (f.Key, f.Path.ToUpperInvariant())).ToHashSet();
        var fresh = stored.Where(f => !names.Contains((f.Key, f.Path.ToUpperInvariant())) && Numbered(f.Path)).GroupBy(f => Kind(f.Key, f.Path)).ToDictionary(g => g.Key, g => g.Count());
        List<KeptFile> lost = [];
        foreach (var file in vanished)
        {
            var kind = Kind(file.Key, file.Path);
            if (Numbered(file.Path) && fresh.GetValueOrDefault(kind) > 0) fresh[kind]--;
            else lost.Add(file with { Gone = true });
        }

        // After a restore everything is as the player wanted it, and the copy before it has the rest.
        bool restored = versions.TakeWhile(v => v != last).Any(v => v.Note is { Kind: BackupKind.BeforeRestore });
        List<SaveLoss> losses = [];
        if (!restored && plan.Part == SaveParts.Saves)
        {
            var usable = versions.Where(v => v.Note is { Kind: not (BackupKind.Snapshot or BackupKind.Conflict) }).ToArray();
            // Not of files that can just as well belong to another game in the same folder.
            var strange = last.Note.Files.Where(f => f.Owner == SaveOwner.Unclear).Select(f => KeptFile.IdOf(last.Note.Places[f.Place].Key, last.Note.Places[f.Place].Folder, f.Path)).ToHashSet();
            var own = lost.Where(f => !strange.Contains(f.Id)).ToArray();
            if (own.Length > 0 && usable.FirstOrDefault(v => FilesOf(v.Note!).Any(f => f.Id == own[0].Id)) is { } holder)
                losses.Add(new(Path.Combine(own[0].Folder, own[0].Path.Replace('/', Path.DirectorySeparatorChar)), own.Length, false, holder.Note!.Time));
            var before = Lengths(last.Note);
            var smaller = stored.Where(f => before.TryGetValue(IdOf(f), out var length) && length >= SmallFile && SaveShelf.Shrunk(f.Length, length)).ToArray();
            if (smaller.Length > 0) losses.Add(new(smaller[0].Source, smaller.Length, true, last.Note.Time));
        }
        return ([.. kept, .. lost], [.. losses], unseen);

        // Only in the folder of this game itself, where the numbers count on.
        bool Held(BackupVersion v) => v.Held && Path.GetDirectoryName(v.File)!.Equals(shelf.FolderOf(plan.GameId, plan.Part), StringComparison.OrdinalIgnoreCase);
        static string Name(BackupVersion v) => Path.GetFileName(v.File);

        static bool Numbered(string path) => path[(path.LastIndexOf('/') + 1)..].Any(char.IsAsciiDigit);
        static (string, string, string) Kind(string key, string path) => (key, path[..(path.LastIndexOf('/') + 1)].ToUpperInvariant(), Path.GetExtension(path).ToUpperInvariant());
        (string, string, string) IdOf(SaveFile file) => KeptFile.IdOf(file.Key, plan.Places[file.Place].Folder, file.Path);
    }

    private static IEnumerable<KeptFile> FilesOf(SaveNote note) => note.Files.Select(f => new KeptFile(note.Places[f.Place].Key, note.Places[f.Place].Folder, f.Path));

    private static Dictionary<(string, string, string), long> Lengths(SaveNote note)
    {
        Dictionary<(string, string, string), long> lengths = [];
        foreach (var f in note.Files) lengths.TryAdd(KeptFile.IdOf(note.Places[f.Place].Key, note.Places[f.Place].Folder, f.Path), f.Length);
        return lengths;
    }

    // Null: nobody can say.
    private bool? OnTheDisk(string path)
    {
        try { return disk.Find(path) is { Folder: false }; }
        catch (Exception error) when (SaveDisk.Failed(error)) { return null; }
    }
}
