using System.Diagnostics;
using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Mods;

// Problem: nothing was changed. Left: mods that stayed as they are, because somebody has changed them meanwhile or Sofaro cannot move them.
public sealed record ModResult(string? Problem = null, string[]? Left = null);

// Every change of the disk goes through here, so a test can break any single one of them.
internal class ModDisk
{
    public virtual void MakeFolder(string path) => Directory.CreateDirectory(path);
    // Never replaces anything. On one drive it is one step for Windows.
    public virtual void Move(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to, overwrite: false);
    }
    // Whole or not at all, and never over another one.
    public virtual void Note(string path, byte[] content)
    {
        var part = $"{path}.{Guid.NewGuid():N}.part";
        CacheFile.WriteThrough(part, content);
        File.Move(part, path, overwrite: false);
    }
    // Done. Nothing is deleted, so it goes beside the older ones.
    public virtual void DropNote(string path)
    {
        var done = Path.Combine(Path.GetDirectoryName(path)!, "done");
        Directory.CreateDirectory(done);
        File.Move(path, Path.Combine(done, $"{Path.GetFileNameWithoutExtension(path)}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json"));
    }
    // Only an empty one.
    public virtual void DropFolder(string path) => Directory.Delete(path, recursive: false);
}

/// <summary>Switches mods on and off by moving them inside the folder of their game. Nothing is ever deleted, and nothing moves while a game runs or starts.
/// Before the first move a note says all of them, so a change that was cut off goes back exactly. Only when every part was seen again is the note put away.
/// One lock for each game keeps every look and every switch apart, also those of another Sofaro. Notes and locks lie in Sofaro's own folder.</summary>
public sealed class ModSwitch
{
    private readonly string folder;
    private readonly Func<string, bool> running; // Whether a program of this folder runs.
    private readonly ModDisk disk;
    private readonly Lock gate = new();
    private readonly HashSet<string> moving = new(StringComparer.Ordinal); // Games whose files are being moved right now.
    private bool playing;

    public ModSwitch(string folder, Func<string, bool> running) : this(folder, running, new()) { }
    internal ModSwitch(string folder, Func<string, bool> running, ModDisk disk) => (this.folder, this.running, this.disk) = (folder, running, disk);

    // How long somebody waits for another look or switch of the same game.
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(10);

    private sealed record Noted(int Version, string Folder, Step[] Steps, string[] Made)
    {
        public const int Current = 1;
    }
    private sealed record Step(string From, string To);

    private string NoteOf(string game) => Path.Combine(folder, CoverPalette.FileStem(game) + ".moving.json");

    private static string Close => Say.It("The game is running. Close it first, because it uses its mods.");
    private static string Busy => Say.It("The mods of this game are being changed right now. Try it again in a moment.");

    // Starting and moving. Whoever comes first wins, on any thread.

    // Null: the game may start, and nothing is moved until Playing(false). Otherwise what stands in the way. Confirmed: the player knows that a change
    // could not be taken back and wants to play all the same.
    public string? Start(string game, bool confirmed = false)
    {
        lock (gate)
        {
            if (moving.Contains(game)) return Busy;
            if (!confirmed && Unfinished(game)) return Say.It("A change of the mods was cut off. It is being taken back. Try it again in a moment.");
            playing = true;
            return null;
        }
    }

    // Every frame. A game can also be found running, and a start can fail.
    public void Playing(bool now)
    {
        lock (gate) playing = now;
    }

    // A change was cut off and is not taken back yet.
    public bool Unfinished(string game) => File.Exists(NoteOf(game));

    private T Moves<T>(string game, Func<string, T> no, Func<T> act)
    {
        lock (gate)
        {
            if (playing) return no(Close);
            moving.Add(game);
        }
        try { return act(); }
        finally { lock (gate) moving.Remove(game); }
    }

    // Null: somebody else had it all the time.
    private FileStream? Enter(string game)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, CoverPalette.FileStem(game) + ".lock");
        for (long until = Environment.TickCount64 + (long)Patience.TotalMilliseconds; ;)
        {
            try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (File.Exists(path)) { }
            if (Environment.TickCount64 >= until) return null;
            Thread.Sleep(25);
        }
    }

    // Looks what is there. A change that was cut off is taken back first. Null as the scan: Problem says why. Others: folders of other games.
    public (ModScan? Scan, string? Problem) Look(string game, string place, IEnumerable<string>? others = null, CancellationToken stop = default)
    {
        try
        {
            using var turn = Enter(game);
            return turn == null ? (null, Busy) : Seen(game, place, others, stop);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (null, Unread(error)); }
    }

    // Only what was cut off, before a start. Null: nothing is left over.
    public string? Mend(string game, string place)
    {
        if (!Unfinished(game)) return null;
        try
        {
            using var turn = Enter(game);
            return turn == null ? Busy : Moves(game, no => no, () => TakeBack(game, place));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Unread(error); }
    }

    // The player leaves everything as it lies now. The note is kept beside the older ones.
    public bool LeaveIt(string game)
    {
        try
        {
            using var turn = Enter(game);
            if (turn == null) return false;
            if (Unfinished(game)) disk.DropNote(NoteOf(game));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Unread(Exception error)
    {
        Trace.TraceWarning($"Mods: {error.Message}");
        return Say.It("The mods of this game could not be read.");
    }

    // With the lock.
    private (ModScan? Scan, string? Problem) Seen(string game, string place, IEnumerable<string>? others, CancellationToken stop) =>
        Unfinished(game) && Moves(game, no => no, () => TakeBack(game, place)) is { } problem ? (null, problem) : (ModFolder.Scan(place, others, stop), null);

    // On: the keys of all mods that are to be on. Seen is what the player had before their eyes.
    public ModResult Switch(string game, ModScan seen, IReadOnlyCollection<string> on)
    {
        if (running(seen.Folder)) return new(Close);
        try
        {
            using var turn = Enter(game);
            return turn == null ? new(Busy) : Moves(game, no => new(no), () => Switched(game, seen, on));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(Unread(error)); }
    }

    private ModResult Switched(string game, ModScan seen, IReadOnlyCollection<string> on)
    {
        if (Unfinished(game) && TakeBack(game, seen.Folder) is { } cut) return new(cut);
        var now = ModFolder.Scan(seen.Folder, seen.Others);
        List<string> left = [];
        List<ModMove> moves = [];
        foreach (var one in seen.Found.Where(one => one.Mod.On != on.Contains(one.Mod.Key, StringComparer.OrdinalIgnoreCase)))
        {
            var same = now.Found.FirstOrDefault(other => other.Mod.Key == one.Mod.Key);
            if (one.Mod.Stays || same == null || same.Mod.Stays || same.Mod.On != one.Mod.On || same.Stamp != one.Stamp || !same.Moves.SequenceEqual(one.Moves)) left.Add(one.Mod.Name);
            else moves.AddRange(same.Moves);
        }
        if (moves.Count == 0) return new(null, left.Count == 0 ? null : [.. left]);
        var note = NoteOf(game);
        bool noted = false;
        try
        {
            var aims = moves.Select(move => move.To).ToArray();
            if (aims.Any(Path.Exists) || aims.Distinct(StringComparer.OrdinalIgnoreCase).Count() != aims.Length) return new(Say.It("Something with the same name lies in the way. Nothing was changed."));
            string[] made = [.. aims.Select(aim => Path.GetDirectoryName(aim)!).Distinct(StringComparer.OrdinalIgnoreCase).Where(place => place.EndsWith(ModFolder.Off, StringComparison.OrdinalIgnoreCase) && !Path.Exists(place))];
            // It can have been started from somewhere else while this one waited for its turn and looked through the folder.
            if (running(seen.Folder)) return new(Close);
            disk.Note(note, JsonSerializer.SerializeToUtf8Bytes(new Noted(Noted.Current, seen.Folder, [.. moves.Select(move => new Step(move.From, move.To))], made)));
            noted = true;
            foreach (var move in moves) Go(seen.Folder, move.From, move.To);
            // As long as the note is there, the next look takes everything back. So it is the note that says whether this is done.
            try { disk.DropNote(note); }
            catch (Exception error) when ((error is IOException or UnauthorizedAccessException) && !File.Exists(note)) { }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Mods: {error.Message}");
            // It can have been written although it says no.
            return new((noted || File.Exists(note) ? TakeBack(game, seen.Folder) : null) ?? Say.It("The mods could not be moved. Everything is as it was."));
        }
        Tidy(seen.Folder, moves.Select(move => Path.GetDirectoryName(move.From)!));
        return new(null, left.Count == 0 ? null : [.. left]);
    }

    private void Go(string root, string from, string to)
    {
        if (!Inside(root, from) || !Inside(root, to)) throw new IOException("A folder has become a link, or it lies somewhere else.");
        var parent = Path.GetDirectoryName(to)!;
        if (!Directory.Exists(parent)) disk.MakeFolder(parent);
        disk.Move(from, to);
    }

    // Null: every part was seen again where it belongs, and the note is put away. Otherwise the note stays. Goes from the last step to the first.
    private string? TakeBack(string game, string place)
    {
        var path = NoteOf(game);
        var problem = Say.It("A change of the mods was cut off and could not be taken back yet. Close the game and everything that uses its folder, then look again.");
        try
        {
            Noted? note = null;
            try { note = JsonSerializer.Deserialize<Noted>(File.ReadAllBytes(path)); } catch (JsonException) { }
            // Nothing in it is believed: it says what is moved, and it lies in a folder that anybody can write to.
            if (note is not { Version: Noted.Current, Folder.Length: > 3, Steps: not null, Made: not null } || !Path.IsPathFullyQualified(note.Folder) || note.Steps.Any(step => step is not { From: not null, To: not null })
                || note.Steps.SelectMany(step => new[] { step.From, step.To }).Concat(note.Made).Any(one => one == null || !Lies(note.Folder, one)) || note.Made.Any(one => !one.EndsWith(ModFolder.Off, StringComparison.OrdinalIgnoreCase)))
                return Say.It("A change of the mods was cut off, and the note about it is damaged. Sofaro does not know what belongs where and moves nothing.");
            place = Path.TrimEndingDirectorySeparator(Path.GetFullPath(place));
            if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(note.Folder)), place, StringComparison.OrdinalIgnoreCase))
                return Say.It($"A change of the mods was cut off in {note.Folder}, and the game lies in {place} now. Sofaro does not guess and moves nothing.");
            if (!Directory.Exists(place)) return Say.It("A change of the mods was cut off, and the folder of the game is not there right now. It is taken back when the folder is there again.");
            if (running(place)) return Close;
            List<string> gone = [];
            for (int i = note.Steps.Length - 1; i >= 0; i--)
            {
                var step = note.Steps[i];
                if (Path.Exists(step.From)) continue; // It was not moved, or somebody has put another one there. Then both stay.
                if (Path.Exists(step.To)) Go(place, step.To, step.From);
                // A file in a folder that was to be moved before it, and never was.
                else if (!note.Steps[..i].Any(earlier => ModFolder.Below(earlier.To, step.From) && Path.Exists(earlier.From) && !Path.Exists(earlier.To))) gone.Add(Path.GetFileName(step.From));
            }
            if (gone.Count > 0) return Say.It($"A change of the mods was cut off. Everything else is back, but this is not there any more: {string.Join(", ", gone.Take(3))}.");
            Tidy(place, note.Made);
            disk.DropNote(path);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Mods, taking back: {error.Message}");
            return File.Exists(path) ? problem : null;
        }
    }

    // A folder of ours that has become empty. It holds nothing, so nothing is lost.
    private void Tidy(string root, IEnumerable<string> places)
    {
        foreach (var place in places.Distinct(StringComparer.OrdinalIgnoreCase))
            try
            {
                if (place.EndsWith(ModFolder.Off, StringComparison.OrdinalIgnoreCase) && Inside(root, place) && ModFolder.IsFolder(place) && !Directory.EnumerateFileSystemEntries(place).Any()) disk.DropFolder(place);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // By its name alone, without ".." or a second way to write it.
    private static bool Lies(string root, string path) => Path.IsPathFullyQualified(path) && Path.GetFullPath(path) == path && ModFolder.Below(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), path);

    // Below the folder of the game, and none of the folders on the way there that exist is a link.
    private static bool Inside(string root, string path)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Lies(root, path) || !ModFolder.IsFolder(root)) return false;
        for (var at = Path.GetDirectoryName(path); at != null && at.Length > root.Length; at = Path.GetDirectoryName(at))
            if (Path.Exists(at) && !ModFolder.IsFolder(at)) return false;
        return true;
    }

    // Whether one of these programs belongs to the folder. Windows does not say the path of every one, then its name decides.
    public static bool Runs(string place, IEnumerable<(string Name, string? Path)> programs)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(place)) + Path.DirectorySeparatorChar;
        HashSet<string>? own = null;
        foreach (var (name, path) in programs)
            if (path != null ? path.StartsWith(root, StringComparison.OrdinalIgnoreCase) : (own ??= Programs(place)).Contains(Path.GetFileNameWithoutExtension(name) is var plain && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? plain : name)) return true;
        return false;
    }

    private static HashSet<string> Programs(string place)
    {
        try
        {
            return Directory.EnumerateFiles(place, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Select(file => Path.GetFileNameWithoutExtension(file)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}
