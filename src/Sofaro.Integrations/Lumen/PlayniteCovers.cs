using System.Text.Json;
using Sofaro.Integrations.Covers;
using Sofaro.Integrations.Facts;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Lumen;

// Taken: new in the profile. Unusable: there was a picture, but Sofaro cannot show it. Both are games, not files.
// Problem is for the player, Detail for the log.
public sealed record PlayniteCoverResult(int Taken, int Unusable, bool Stopped = false, string? Problem = null)
{
    public string? Detail { get; init; }
}

// Copies the covers the player already has in Playnite into the profile, before anything is looked for on the internet.
// What is left to do stands in a file, so it goes on after a game and after the next start. Playnite's folder is only read.
// A cover Sofaro found itself gives way to the one the player had, and one of the player never does.
// The other way round when the entry of Playnite is most likely another game: then its cover is only better than none.
public sealed class PlayniteCovers
{
    private const long Largest = 32 * 1024 * 1024;
    private const int SpaceEvery = 50;
    private sealed record Owed(string Pictures, Dictionary<string, string[]> Games, int Total = 0);

    private readonly CoverFolder covers;
    private readonly string due, bad;
    private HashSet<string>? unshown; // Pictures Sofaro cannot show, as "game|path". Another picture of that game is tried again.
    private readonly Lock gate = new();
    private int notes; // Counts what Owe wrote: an import can end while the covers of the one before are copied.
    private volatile bool open;
    private readonly Func<long> free;
    private volatile Tuple<int, int>? progress;

    public PlayniteCovers(string profile) : this(profile, () => Space.Free(profile)) { }

    internal PlayniteCovers(string profile, Func<long> free)
    {
        this.free = free;
        covers = new(profile);
        due = Path.Combine(profile, "lookup", "playnite-covers.json");
        bad = Path.Combine(profile, "lookup", "playnite-covers-unusable.json");
        open = File.Exists(due);
    }

    public bool Open => open;

    // Why the copying stands still, for the player.
    public string? Problem { get; private set; }

    // How many of all games are done, also those of earlier sessions. Null until the copying has begun.
    public (int Done, int Total)? Progress => progress is { } p ? (p.Item1, p.Item2) : null;

    // Whether a cover from Playnite would be taken for this game. Opens no file.
    public bool Wants(string id, FactsFile? facts) => !covers.Holds(id) || facts?.FoundCover(id) != null && !facts.Doubts(id);

    // On a worker.
    public bool Wants(string id, string cover, FactsFile? facts)
    {
        lock (gate) unshown ??= [.. CacheFile.Read<string[]>(bad) ?? []];
        return Wants(id, facts) && !unshown.Contains($"{id}|{cover}");
    }

    // Several entries of Playnite can be one game here. The best proven one comes first, and its picture counts first.
    public void Owe(PlayniteFolder folder, IEnumerable<(string GameId, string Cover)> wanted, FactsFile? facts = null)
    {
        var games = wanted.GroupBy(one => one.GameId, StringComparer.Ordinal).Where(game => game.Any(one => Wants(one.GameId, one.Cover, facts)))
            .ToDictionary(game => game.Key, game => game.Select(one => one.Cover).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), StringComparer.Ordinal);
        if (games.Count == 0) return;
        lock (gate)
        {
            // Looked at again while they are being copied: the note already says all of it.
            if (open && CacheFile.Read<Owed>(due) is { Games: { } noted } old && old.Pictures == folder.Pictures &&
                games.All(game => noted.TryGetValue(game.Key, out var paths) && paths?.SequenceEqual(game.Value) == true)) return;
            // What is done already stays counted when the import is looked at again.
            int done = open && progress is { } p ? p.Item1 : 0;
            CacheFile.Write(due, new Owed(folder.Pictures, games, done + games.Count));
            if (progress != null) progress = Tuple.Create(done, done + games.Count);
            notes++;
            open = true;
        }
    }

    // On a worker. Resolve gives the id a game has now, and cover hears of every new picture. First names the games whose covers
    // the player looks at, the most important one first. It is asked before every picture.
    public PlayniteCoverResult Run(Func<string, string> resolve, Action<string> cover, CancellationToken stop, FactsFile? facts = null, Func<IReadOnlyList<string>>? first = null)
    {
        int taken = 0, unusable = 0, unread = 0, note;
        List<KeyValuePair<string, string[]>> held = [];
        // Covers another program holds, or the shell is just reading. They are tried once more after all others.
        HashSet<string> tried = new(StringComparer.Ordinal);
        var again = new Queue<string>();
        List<string> failed = [];
        Owed? read;
        Problem = null;
        lock (gate)
        {
            // A virus scanner or a backup can hold it. That says nothing about its content.
            try { read = File.Exists(due) ? JsonSerializer.Deserialize<Owed>(File.ReadAllBytes(due)) : null; }
            catch (JsonException) { read = null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(0, 0, Problem: "The list of covers cannot be read right now.") { Detail = error.Message }; }
            note = notes;
        }
        if (read is not { Pictures: not null, Games: not null } owed) return End([]);
        var left = new Dictionary<string, string[]>(owed.Games, StringComparer.Ordinal);
        var order = new Queue<string>(owed.Games.Keys);
        var now = owed.Games.Keys.ToLookup(resolve, StringComparer.Ordinal);
        int total = Math.Max(owed.Total, left.Count);
        for (int seen = 0; left.Count > 0; seen++)
        {
            progress = Tuple.Create(total - left.Count - held.Count, total);
            if (stop.IsCancellationRequested) return End(left, stopped: true);
            if (seen % SpaceEvery == 0 && free() < Space.Least) return End(left, Space.Short);
            var old = first?.Invoke().SelectMany(id => now[id]).FirstOrDefault(one => left.ContainsKey(one) && !tried.Contains(one));
            while (old == null && order.TryDequeue(out var next)) if (left.ContainsKey(next) && !tried.Contains(next)) old = next;
            old ??= again.Dequeue();
            var paths = left[old];
            var id = resolve(old);
            var mark = facts?.FoundCover(id);
            if (paths == null || (mark == null || facts!.Doubts(id)) && covers.Has(id))
            {
                left.Remove(old);
                continue;
            }
            byte[]? picture = null;
            bool locked = false;
            foreach (var path in paths)
            {
                try { picture = Picture(owed.Pictures, path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { locked = true; }
                if (picture != null) break;
            }
            if (picture == null)
            {
                // A drive that is not there now may be back at the next start.
                if (!Directory.Exists(owed.Pictures)) return End(left, "The pictures of Playnite are not there.");
                if (locked)
                {
                    held.Add(new(old, paths));
                    unread++;
                }
                else
                {
                    unusable++;
                    failed.AddRange(paths.Select(path => $"{id}|{path}"));
                }
                left.Remove(old);
                continue;
            }
            try
            {
                // What the player put beside a found one comes to light. Otherwise the found one stays until the new one is there.
                if (mark != null && covers.Hides(id, mark)) covers.Forget(id, mark);
                bool saved = covers.Save(id, picture, mark);
                facts?.SetFoundCover(id, null);
                if (saved && facts?.Doubts(id) == true) facts.SetDoubtedCover(id, CoverFolder.Mark(picture));
                if (!saved)
                {
                    left.Remove(old);
                    continue;
                }
            }
            catch (CoverInUseException)
            {
                if (tried.Add(old)) again.Enqueue(old);
                else
                {
                    held.Add(new(old, paths));
                    left.Remove(old);
                }
                continue;
            }
            // A full disk would fail for all the others too.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return End(left, "Covers cannot be saved.") with { Detail = error.Message }; }
            left.Remove(old);
            taken++;
            cover(id);
        }
        progress = Tuple.Create(total - held.Count, total);
        int busy = held.Count - unread;
        List<string> problems = [];
        if (unread > 0) problems.Add(unread == 1 ? "1 cover of Playnite cannot be read right now." : $"{unread} covers of Playnite cannot be read right now.");
        if (busy > 0) problems.Add(busy == 1 ? "1 cover is in use and comes later." : $"{busy} covers are in use and come later.");
        return End([], problems.Count == 0 ? null : string.Join(' ', problems));

        // The note keeps only what is left, so nothing that is done is read again.
        PlayniteCoverResult End(IEnumerable<KeyValuePair<string, string[]>> left, string? problem = null, bool stopped = false)
        {
            Problem = problem;
            lock (gate)
            {
                Remember();
                // A newer note is the work of the next run.
                if (note != notes) return new(taken, unusable, Stopped: true);
                Dictionary<string, string[]> rest = new(held.Concat(left), StringComparer.Ordinal);
                if (rest.Count == 0)
                {
                    CacheFile.Remove(due);
                    open = false;
                }
                else if (read is { Games: { } all } && rest.Count < all.Count)
                {
                    try { CacheFile.Write(due, read with { Games = rest }); }
                    // The old note names more than is left. That only costs time.
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            return new(taken, unusable, stopped, problem);
        }

        void Remember()
        {
            try
            {
                facts?.Save();
                if (failed.Count == 0) return;
                unshown ??= [.. CacheFile.Read<string[]>(bad) ?? []];
                unshown.UnionWith(failed);
                CacheFile.Write(bad, unshown.ToArray());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Saved with the next change.
        }
    }

    // Null: no path inside the folder, gone, or nothing Sofaro can show. The next source is asked then. Throws when it is locked.
    private static byte[]? Picture(string folder, string path)
    {
        // An entry can also hold an address of the internet or a path to any other place.
        if (string.IsNullOrWhiteSpace(path) || path.Contains(':') || path.StartsWith('\\') || path.StartsWith('/')) return null;
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            var file = Path.GetFullPath(Path.Combine(root, path));
            if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || new FileInfo(file) is not { Exists: true, Length: > 0 and <= Largest }) return null;
            var data = OtherFile.Read(file);
            return Covers.Picture.Check(data) == PictureState.Fine ? data : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or FileNotFoundException or DirectoryNotFoundException) { return null; }
    }
}
