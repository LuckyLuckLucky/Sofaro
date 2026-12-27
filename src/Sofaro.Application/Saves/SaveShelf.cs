using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Sofaro.Application.Saves;

// The defaults.
public sealed record KeepRules(int Automatic = 10, int Weeks = 8, int Safety = 5, int SafetyDays = 30);

// The folder with all backups. One folder per game: games/<id>/000012-20261222-201500.zip
// A file named .part is not finished and never counts.
// Owed is the folder for what still needs a backup. It does not lie beside the backups: their drive can be away when a game ends.
internal sealed partial class SaveShelf(SaveDisk disk, string root, TimeProvider clock, KeepRules rules, string owed)
{
    // Changed by the screen. A clean-up on the worker reads them once, at its beginning.
    internal volatile KeepRules Rules = rules;

    private const int NoteLimit = 64 << 20;

    internal string Root => root;

    // A backup goes now by the rules of the clean-up, and for no other reason. It is still there.
    internal Action<string>? Cleaning;

    // Shared by every operation that writes, also in another Sofaro.
    internal IDisposable? Enter(Func<TimeSpan, bool> pause)
    {
        disk.MakeFolder(root);
        for (int i = 0; ; i++)
        {
            if (disk.Lock(Path.Combine(root, "in-use.lock")) is { } held) return held;
            if (i == 240 || !pause(TimeSpan.FromMilliseconds(500))) return null;
        }
    }

    // Readable, but always different for different ids, also where the file system ignores case.
    internal string FolderOf(string gameId, string part = SaveParts.Saves)
    {
        var name = new string([.. gameId.Take(40).Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_')]);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(gameId)))[..12];
        return Path.Combine(root, "games", $"{name}-{hash}{(part == SaveParts.Saves ? "" : "-" + part)}");
    }

    // Newest first. Damaged files are listed too, without a description. So are files that cannot be read right now,
    // unless the caller has to know all of them.
    internal BackupVersion[] Versions(IEnumerable<string> gameIds, string part, bool strict = false)
    {
        List<BackupVersion> found = [];
        foreach (var id in gameIds.Distinct(StringComparer.Ordinal))
        {
            var folder = FolderOf(id, part);
            if (disk.Find(folder) is not { Folder: true }) continue;
            var names = disk.List(folder).Where(e => !e.Folder).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in names.Where(name => name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            {
                var file = Path.Combine(folder, name);
                SaveNote? note = null;
                bool held = false;
                try { note = SaveArchive.Read(disk, file); }
                catch (Exception error) when (!strict && SaveDisk.Failed(error) || error is InvalidDataException) { held = error is not InvalidDataException; }
                // Copied into the wrong folder by hand: not a backup of this game.
                if (note != null && (note.GameId != id || note.Part != part)) note = null;
                found.Add(new(file, NumberOf(name), note, names.Contains(name + ".keep"), held));
            }
        }
        return [.. found.OrderByDescending(v => gameIds.First() == v.Note?.GameId ? 1 : 0).ThenByDescending(v => v.Number)
            .ThenByDescending(v => v.Note?.Time).ThenByDescending(v => v.File, StringComparer.Ordinal)];
    }

    internal static int NumberOf(string name) =>
        name.Length > 7 && name[6] == '-' && int.TryParse(name[..6], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    // A new name that no file has, not even an unfinished one.
    internal string NewFile(string folder)
    {
        int last = disk.List(folder).Select(e => NumberOf(e.Name)).Append(0).Max();
        return Path.Combine(folder, FormattableString.Invariant($"{last + 1:000000}-{clock.GetUtcNow():yyyyMMdd-HHmmss}.zip"));
    }

    // Left behind by a Sofaro that was stopped. Only called while holding the lock, so nobody is writing them.
    internal void Sweep(string folder)
    {
        foreach (var entry in disk.List(folder).Where(e => !e.Folder && e.Name.EndsWith(".zip.part", StringComparison.OrdinalIgnoreCase)))
            disk.Delete(Path.Combine(folder, entry.Name));
    }

    internal void Pin(BackupVersion version, bool pinned)
    {
        if (pinned) disk.Write(version.File + ".keep", []);
        else disk.Delete(version.File + ".keep");
    }

    // What the backups say about the owner of a file. Of every other game the newest good one is enough, together with
    // all that came after it: in an incomplete one a locked file is missing that still belongs to that game.
    // Strict for a restore: one that cannot be read could be the one that says "this file is not yours alone".
    internal SaveClaims Claims(SaveGame game, bool strict)
    {
        var mine = Versions(game.Ids, SaveParts.Saves, strict).Where(v => v.Note != null).Select(v => v.Note!).ToArray();
        // Shared was a decision too: this game wrote it, and another one as well. Whose it is today is asked anew.
        var own = mine.SelectMany(note => Rows(note, SaveOwner.Shared));
        var kept = mine.SelectMany(note => note.Files.Select(f => f.Place).Distinct().Select(i => note.Places[i])).DistinctBy(p => p.Place);
        List<SaveClaim> others = [];
        var games = Path.Combine(root, "games");
        var folders = game.Ids.Select(id => FolderOf(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (disk.Find(games) is { Folder: true })
            foreach (var folder in disk.List(games).Where(e => e.Folder && !folders.Contains(Path.Combine(games, e.Name))))
            {
                HashSet<(string, string)>? former = null; // After the good one: the places only an older one knows.
                foreach (var file in disk.List(Path.Combine(games, folder.Name)).Where(e => e.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).OrderByDescending(e => e.Name, StringComparer.Ordinal))
                {
                    try
                    {
                        var note = SaveArchive.Read(disk, Path.Combine(games, folder.Name, file.Name));
                        if (note.Part != SaveParts.Saves) break;
                        // These two can hold only a few of its files.
                        if (note.Files.Length == 0 || note.Kind == BackupKind.Conflict) continue;
                        others.AddRange(Rows(note, SaveOwner.Shared).Where(row => former == null || former.Contains((row.Key, row.Folder.ToUpperInvariant()))));
                        if (note.Complete && note.Kind != BackupKind.Snapshot)
                        {
                            if (former == null) former = [.. (note.Former ?? []).Select(p => p.Place)];
                            else former.ExceptWith(note.Files.Select(f => note.Places[f.Place].Place));
                        }
                        if (former is { Count: 0 }) break;
                    }
                    catch (Exception error) when (!strict && SaveDisk.Failed(error) || error is InvalidDataException) { }
                }
            }
        return new([.. own.Distinct()], [.. others], [.. kept]);

        static IEnumerable<SaveClaim> Rows(SaveNote note, SaveOwner most) => note.Files.Where(f => f.Owner <= most)
            .Select(f => new SaveClaim(note.GameId, note.Title, note.Places[f.Place].Key, note.Places[f.Place].Folder, f.Path, Sure: f.Owner == SaveOwner.Game));
    }

    // Small notes

    internal SaveStatus? Status(string gameId) => Status(gameId, out _);

    private SaveStatus? Status(string gameId, out bool damaged) => Note(Path.Combine(FolderOf(gameId), "status.json"), SaveJson.Default.SaveStatus, out damaged);

    // Never null and never an exception for a damaged note, but one for a note that cannot be read right now: nobody may write over it then.
    // The version before this one had the names only in the status.
    internal SaveNamesNote Names(string gameId)
    {
        if (Note(NamesFile(gameId), SaveJson.Default.SaveNamesNote, out bool damaged) is { } note) return note;
        if (Status(gameId, out bool other) is { } status && (status.Names != null || !damaged)) return new(status.Names ?? []);
        return new([], Lost: damaged || other || disk.Find(FolderOf(gameId)) is { Folder: true } && disk.List(FolderOf(gameId)).Any(e => e.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)));
    }

    private string JoinedFile(string gameId) => Path.Combine(FolderOf(gameId), "joined.json");

    internal string[] JoinedInto(string gameId) => Note(JoinedFile(gameId), SaveJson.Default.SaveJoinedNote)?.Ids ?? [];

    // Without this note the backup is only shown at one of the two later, so a problem with it is none of the backup.
    internal void SetJoined(string gameId, string into)
    {
        try { if (JoinedInto(gameId) is var ids && !ids.Contains(into)) Write(JoinedFile(gameId), new([.. ids, into]), SaveJson.Default.SaveJoinedNote); }
        catch (Exception error) when (SaveDisk.Failed(error)) { }
    }

    internal bool HasNames(string gameId) => disk.Has(NamesFile(gameId));

    internal void SetNames(string gameId, SaveNamesNote names) => Write(NamesFile(gameId), names, SaveJson.Default.SaveNamesNote);

    private string NamesFile(string gameId) => Path.Combine(FolderOf(gameId), "names.json");

    internal void SetStatus(string gameId, SaveStatus status) => Write(Path.Combine(FolderOf(gameId), "status.json"), status, SaveJson.Default.SaveStatus);

    internal string JournalFile(string id) => Path.Combine(root, "restore", id + ".json");

    internal void SetJournal(RestoreJournal journal) => Write(JournalFile(journal.Id), journal, SaveJson.Default.RestoreJournal);

    // On a full drive no note can be written again. Another name needs no room, and says the same: everything is in place.
    private const string Ended = ".done";

    internal void EndJournal(string id) => disk.Move(JournalFile(id), JournalFile(id + Ended));

    internal void ClearJournal(string id)
    {
        disk.Delete(JournalFile(id));
        disk.Delete(JournalFile(id + Ended));
        disk.Delete(JournalFile(id) + ".part"); // Begun on a full drive.
    }

    // The note stays, but nobody is asked about it any more.
    internal void LeaveJournal(string id)
    {
        var file = disk.Has(JournalFile(id)) ? JournalFile(id) : JournalFile(id + Ended);
        disk.Move(file, JournalFile(id) + ".given-up");
    }

    // Null for a note that is damaged. It still means that a restore was cut off.
    internal (string Id, RestoreJournal? Value)[] Journals() => [.. Notes(Path.Combine(root, "restore"), SaveJson.Default.RestoreJournal)
        .Select(note => note.Name.EndsWith(Ended, StringComparison.Ordinal) ? (note.Name[..^Ended.Length], note.Value == null ? null : note.Value with { Done = true }) : note)];

    private (string Name, T? Value)[] Notes<T>(string folder, JsonTypeInfo<T> type) where T : class
    {
        if (disk.Find(folder) is not { Folder: true }) return [];
        return [.. disk.List(folder).Where(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Name, StringComparer.Ordinal)
            .Select(e => (Path.GetFileNameWithoutExtension(e.Name), Note(Path.Combine(folder, e.Name), type)))];
    }

    private T? Note<T>(string path, JsonTypeInfo<T> type) where T : class => Note(path, type, out _);

    // Damaged: something is there, but it says nothing.
    private T? Note<T>(string path, JsonTypeInfo<T> type, out bool damaged) where T : class
    {
        damaged = false;
        try
        {
            if (disk.Bytes(path, NoteLimit) is not { } data) return null;
            var note = JsonSerializer.Deserialize(data, type);
            damaged = note == null;
            return note;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException) { damaged = true; return null; }
    }

    private void Write<T>(string path, T value, JsonTypeInfo<T> type)
    {
        disk.MakeFolder(Path.GetDirectoryName(path)!);
        disk.Write(path, JsonSerializer.SerializeToUtf8Bytes(value, type));
    }
}
