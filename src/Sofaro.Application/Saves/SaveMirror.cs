using System.Text.Json;

namespace Sofaro.Application.Saves;

public enum MirrorState { Off, Fine, Away, Full, Failed }

// Files and Bytes: what lies there now. Left: how many could not be copied yet.
public sealed record MirrorResult(MirrorState State, int Files = 0, long Bytes = 0, int Left = 0);

/// <summary>A second copy of every backup in a folder that the player chose, for example one that OneDrive, Dropbox or Syncthing brings to the cloud.
/// The backups themselves stay in Sofaro's own folder: a restore, the clean-up and the locks never depend on a folder that another program works in.
/// So nothing is ever moved or switched, and whatever happens to the copies, no backup is lost by it.</summary>
/// <remarks>Used on the worker of the saves, only the choice of the folder comes from the page. Each Sofaro has a folder of its own there, named after the PC and a number that it keeps, so neither two PCs nor two
/// people at one PC ever write the same file.</remarks>
public sealed class SaveMirror(SaveDisk disk, string root, string file, string pc)
{
    private const long Reserve = 500L << 20;
    private sealed record Chosen(string? Folder, string? Id = null);
    private sealed record Copied(long Length, DateTime Modified);

    private readonly Dictionary<string, (long Length, string Hash)> gone = new(StringComparer.OrdinalIgnoreCase); // What the clean-up has taken away, below the root, and what was in it.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Copied> same = new(StringComparer.OrdinalIgnoreCase); // Copies that were compared with their backup since the start, as they were then.
    private readonly Lock sync = new();
    private string? folder, id;
    private bool read;
    internal Func<string> NewId { get; init; } = () => Guid.NewGuid().ToString("N")[..8];

    // The folder of the player, without what Sofaro makes in it. Null: no copies.
    public string? Folder
    {
        get
        {
            lock (sync)
            {
                Look();
                return folder;
            }
        }
    }

    private void Look()
    {
        if (read) return;
        read = true;
        try { if (disk.Bytes(file, 1 << 16) is { } data && JsonSerializer.Deserialize<Chosen>(data) is { } said) (folder, id) = (said.Folder, said.Id is { Length: 8 } own && own.All(char.IsAsciiLetterOrDigit) ? own : null); }
        catch (Exception error) when (SaveDisk.Failed(error) || error is JsonException or InvalidDataException) { }
    }

    // False: it could not be written down, so nothing has changed. What lies in the old place stays there.
    public bool Choose(string? next)
    {
        lock (sync)
        {
            Look();
            // The number stays, also when the copies are switched off: with a new one all of them would be made again beside the old ones.
            var number = id ?? NewId();
            try { disk.Write(file, JsonSerializer.SerializeToUtf8Bytes(new Chosen(next, number))); }
            catch (Exception error) when (SaveDisk.Failed(error))
            {
                // Switching off works on a full drive too. Only the number is lost then.
                if (next != null) return false;
                try { disk.Delete(file); }
                catch (Exception again) when (SaveDisk.Failed(again)) { return false; }
            }
            if (next != folder) same.Clear();
            (folder, id) = (next, number);
            return true;
        }
    }

    private string PlaceIn(string folder) => Path.Combine(folder, "Sofaro", "Saves", $"{pc}-{id}");

    // The clean-up deletes this backup now, by its rules. Its copy goes later, when everything that is left here lies there too. What is missing here for any other reason stays there.
    internal void Cleaning(string backup)
    {
        try
        {
            if (Folder != null && disk.Find(backup) is { Folder: false } one)
            {
                var hash = disk.Hash(backup);
                lock (sync) gone[Path.GetRelativePath(root, backup)] = (one.Length, hash);
            }
        }
        catch (Exception error) when (SaveDisk.Failed(error)) { } // Then the copy stays, which costs only room.
    }

    // Copies what is not there yet. Can be stopped at any file and goes on with the next one.
    public MirrorResult Run(CancellationToken stop)
    {
        if (Folder is not { } chosen) return new(MirrorState.Off);
        // The folder of the player is never made anew: when it is gone, its program or its drive is gone.
        try { if (disk.Away(chosen) || disk.Find(chosen) is not { Folder: true }) return new(MirrorState.Away); }
        catch (Exception error) when (SaveDisk.Failed(error)) { return new(MirrorState.Away); }

        // Chosen before the folders had a number. What lies in the old one stays there.
        if (id == null && !Choose(chosen)) return new(MirrorState.Failed);
        var target = PlaceIn(chosen);
        int files = 0, left = 0;
        long bytes = 0;
        var state = MirrorState.Fine;
        try
        {
            var games = Path.Combine(root, "games");
            // The backups are gone, and nobody knows why. Then the copies are all there is, and none of them is touched.
            if (disk.Find(games) is not { Folder: true }) return new(MirrorState.Fine);
            foreach (var game in disk.List(games).Where(one => one is { Folder: true, Link: false }))
            {
                string from = Path.Combine(games, game.Name), to = Path.Combine(target, "games", game.Name);
                var there = disk.Find(to) is { Folder: true } ? disk.List(to).Where(one => !one.Folder).ToDictionary(one => one.Name, StringComparer.OrdinalIgnoreCase) : [];
                List<string> here = [];
                bool all = true;
                foreach (var one in disk.List(from).Where(one => !one.Folder && Wanted(one.Name)).OrderBy(one => one.Name, StringComparer.Ordinal))
                {
                    stop.ThrowIfCancellationRequested();
                    bool backup = one.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                    if (there.TryGetValue(one.Name, out var copy) && copy.Length == one.Length && (backup || copy.Modified >= one.Modified))
                    {
                        if (backup) (files, bytes) = (files + 1, bytes + one.Length);
                        if (backup) here.Add(one.Name);
                        continue;
                    }
                    // A backup of this name with another size was changed there by somebody. It is not ours to judge, and the real one is here.
                    if (backup && copy.Name != null)
                    {
                        (left, all) = (left + 1, false);
                        continue;
                    }
                    // The others are still looked at: an old copy of theirs can go and make room.
                    if (state == MirrorState.Full || disk.Free(chosen) is { } free && free - one.Length < Reserve)
                    {
                        (state, left, all) = (MirrorState.Full, left + 1, false);
                        continue;
                    }
                    try
                    {
                        Copy(Path.Combine(from, one.Name), Path.Combine(to, one.Name), backup, stop);
                        if (backup) (files, bytes) = (files + 1, bytes + one.Length);
                        if (backup) here.Add(one.Name);
                        if (backup && disk.Find(Path.Combine(to, one.Name)) is { } made) same[Path.Combine(to, one.Name)] = new(made.Length, made.Modified);
                    }
                    catch (Exception error) when (SaveDisk.Failed(error))
                    {
                        (left, all) = (left + 1, false);
                        state = SaveDisk.Full(error) ? MirrorState.Full : MirrorState.Failed;
                    }
                }
                if (Forget(game.Name, from, to, here, all, stop) is > 0 and var held)
                {
                    left += held;
                    if (state == MirrorState.Fine) state = MirrorState.Failed;
                }
            }
        }
        catch (Exception error) when (SaveDisk.Failed(error)) { return new(MirrorState.Failed, files, bytes, left + 1); }
        return new(state, files, bytes, left);
    }

    // The backups, which of them the player keeps, and under which names a game has saved. The rest means something only on this PC.
    private static bool Wanted(string name) => name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".zip.keep", StringComparison.OrdinalIgnoreCase) || name is "names.json" or "joined.json";

    // Whole under another name, read again, and only then under its own.
    private void Copy(string from, string to, bool backup, CancellationToken stop)
    {
        disk.MakeFolder(Path.GetDirectoryName(to)!);
        var part = to + ".part";
        disk.Delete(part); // Left behind by a round that was stopped.
        try
        {
            using (var source = disk.Read(from))
            using (var copy = disk.Create(part))
            {
                var buffer = new byte[1 << 16];
                int count;
                while ((count = source.Read(buffer)) > 0)
                {
                    stop.ThrowIfCancellationRequested();
                    copy.Write(buffer, 0, count);
                }
                disk.Flush(copy);
            }
            if (disk.Hash(part, stop: stop) != disk.Hash(from, stop: stop)) throw new IOException("The copy is not the same as the backup.");
            if (backup) disk.Move(part, to);
            else disk.Replace(part, to);
        }
        catch (Exception error) when (SaveDisk.Failed(error) || error is OperationCanceledException)
        {
            try { disk.Delete(part); }
            catch (Exception again) when (SaveDisk.Failed(again)) { }
            throw;
        }
    }

    // The copies of what the clean-up took from this game. They go last, and only when every backup that is left here lies there too, byte for byte: whatever
    // happens to the ones here, the ones there are never fewer than they were. Gives how many are held right now. They are tried again in the next round.
    private int Forget(string game, string from, string to, List<string> here, bool all, CancellationToken stop)
    {
        var prefix = Path.Combine("games", game) + Path.DirectorySeparatorChar;
        KeyValuePair<string, (long Length, string Hash)>[] mine;
        lock (sync) mine = [.. gone.Where(one => one.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))];
        if (mine.Length == 0 || !all || here.Count == 0) return 0;
        try { if (!here.All(name => Same(Path.Combine(from, name), Path.Combine(to, name), stop))) return 1; }
        catch (Exception error) when (SaveDisk.Failed(error)) { return 1; }
        int held = 0;
        foreach (var (one, was) in mine)
        {
            stop.ThrowIfCancellationRequested();
            var copy = Path.Combine(to, one[prefix.Length..]);
            try
            {
                // Only when it is really gone here, the rule can have failed to delete it. And only our own copy: one with other content was changed by somebody.
                if (!disk.Has(Path.Combine(root, one)) && disk.Find(copy) is { Folder: false, Link: false } there && there.Length == was.Length && disk.Hash(copy, stop: stop) == was.Hash)
                {
                    disk.Delete(copy);
                    disk.Delete(copy + ".keep");
                }
                lock (sync) gone.Remove(one);
            }
            catch (Exception error) when (SaveDisk.Failed(error)) { held++; }
        }
        return held;
    }

    // Read once since the start, because a cloud may have to bring it first.
    private bool Same(string backup, string copy, CancellationToken stop)
    {
        if (disk.Find(copy) is not { Folder: false } there) return false;
        var now = new Copied(there.Length, there.Modified);
        if (same.GetValueOrDefault(copy) == now) return true;
        if (disk.Hash(copy, stop: stop) != disk.Hash(backup, stop: stop)) return false;
        same[copy] = now;
        return true;
    }
}
