namespace Sofaro.Integrations.Watch;

// A folder whose entries are games or belong to one. Deep: what happens further down also counts. With a pattern it is a list that a
// launcher keeps in files of that name. Hold: somebody may keep it open, otherwise it is only read now and then. Top is the folder above
// it that is held in its place.
public sealed record WatchedFolder(string Source, string Path, bool Deep = true, string Pattern = "*", bool Hold = true, string? Top = null)
{
    internal bool IsList => Pattern != "*";
}

/// <summary>Tells which source of games has to search again, while nothing else needs the PC. It stands still during a game. Whatever came
/// meanwhile is found by one search of every source afterwards. Nothing in the folders is ever changed, and nothing in them is judged here,
/// see SearchTurns.</summary>
/// <remarks>Folders are asked for on a worker at every beginning, when the player comes back and after a search. Whoever holds a folder
/// keeps the player from renaming the one above it, so only the outermost ones are held. Lists of launchers are never held: their dates and
/// sizes are compared every ten seconds. Lists are those that lie in no file, null when one cannot be read.</remarks>
public sealed class LibraryWatch(string[] sources, Func<WatchedFolder[]> folders, Action<string>? log = null, int quiet = SearchTurns.Quiet,
    Func<string, string>? real = null, Func<(string Source, string? State)[]>? lists = null) : IDisposable
{
    private const int DeadAgain = 60_000, Behind = 6; // Behind another window nobody waits for the lists, so they are read more rarely.
    private readonly int step = Math.Clamp(quiet / 20, 20, 500);
    private readonly Lock gate = new();
    private readonly SearchTurns turns = new(quiet); // Guarded by gate.
    private volatile WatchedFolder[] watched = [];
    private Dictionary<string, string>? states; // Of the lists. Only used by the loop, like the one below.
    private long read;
    private CancellationTokenSource? stop;
    private Task loop = Task.CompletedTask;
    private long again;
    private volatile bool ready, back, ended, front = true;

    // From now on nothing slips through. The beginning runs on a worker and can take a moment on a busy PC.
    public bool Ready => ready;

    // Whether Sofaro is the window in front.
    public bool Front { set => front = value; }

    // On: the player wants it, and no game runs. Called again and again, it only acts on a change.
    public void Run(bool on)
    {
        if (!on)
        {
            Stop();
            return;
        }
        // It runs, or the one before is still letting go of its folders.
        if (!loop.IsCompleted) return;
        // It has ended by itself, for example because a folder could not be read. Not at once, or it would try all the time.
        if (stop != null && Now < again) return;
        again = Now + quiet;
        stop?.Dispose();
        stop = new();
        var token = stop.Token;
        loop = Task.Run(() => Loop(token));
    }

    private void Stop()
    {
        ready = false;
        if (stop == null) return;
        stop.Cancel();
        stop.Dispose();
        stop = null;
    }

    // The sources that search now. Empty most of the time, and always after the end: the folders are let go of a moment later, and what happens
    // until then is no news. The next beginning searches everything.
    public string[] Take()
    {
        if (stop == null) return [];
        lock (gate) return turns.Take(Now);
    }

    // Everything is searched now.
    public void TakeAll()
    {
        lock (gate) turns.TakeAll();
    }

    // A search was cut off by a game.
    public void Cut(string[] some)
    {
        lock (gate) foreach (var source in some) turns.Must(source, Now);
    }

    // How a search ended, one line for each source. Length: how long all of them took together.
    public void Ended((string Source, bool Unfinished, bool Failed)[] some, long length, bool changed)
    {
        lock (gate) foreach (var (source, unfinished, failed) in some) turns.Ended(source, Now, length, changed, unfinished, failed);
        ended = true;
    }

    // The player is back from another window.
    public void Return() => back = true;

    private async Task Loop(CancellationToken token)
    {
        List<Watcher> watchers = [];
        try
        {
            Begin(Places());
            Must(soon: false);
            ready = !token.IsCancellationRequested;
            while (true)
            {
                await Task.Delay(step, token).ConfigureAwait(false);
                if (back)
                {
                    back = false;
                    Begin(Places());
                    Must(soon: true);
                }
                else if (ended)
                {
                    ended = false;
                    // A new console or a new library has just been found.
                    if (Places() is var now && !now.SequenceEqual(watched))
                    {
                        var before = watched;
                        Begin(now);
                        // What came there after the search had looked, and before anybody watched.
                        lock (gate) foreach (var source in now.Except(before).Select(folder => folder.Source).Distinct()) turns.Changed(source, Now);
                    }
                }
                foreach (var watcher in watchers) watcher.Check();
                if (Now - read >= (long)quiet * (front ? 1 : Behind)) ReadLists(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException) { log?.Invoke($"Watching for new games ended: {error}"); }
        finally { foreach (var watcher in watchers) watcher.Dispose(); }

        void Begin(WatchedFolder[] all)
        {
            Watcher[] before = [.. watchers];
            watched = all;
            watchers = Watchers(all);
            foreach (var watcher in watchers) watcher.Check();
            // The new ones are there before the old ones go, so nothing slips through between the two.
            foreach (var watcher in before) watcher.Dispose();
            ReadLists(true);
        }

        void Must(bool soon)
        {
            lock (gate) foreach (var source in sources) turns.Must(source, Now, soon);
        }
    }

    private static long Now => Environment.TickCount64;

    private string Real(string path) => real?.Invoke(path) ?? path;

    // By their true paths, as Windows tells of changes.
    private WatchedFolder[] Places() => [.. folders().Select(folder => folder with { Path = Real(folder.Path), Top = folder.Top == null ? null : Real(folder.Top) }).Distinct()];

    // One for the outermost folders. It tells of all that lie in it.
    private List<Watcher> Watchers(WatchedFolder[] all)
    {
        WatchedFolder[] held = [.. all.Where(folder => folder.Hold && !folder.IsList)];
        string[] tops = [.. held.Select(folder => folder.Top is { } top && Lies(folder.Path, top) ? top : folder.Path).Distinct(StringComparer.OrdinalIgnoreCase)];
        return [.. tops.Where(top => !tops.Any(other => other.Length < top.Length && Lies(top, other)))
            .Select(top => new Watcher(top, held.Any(folder => Lies(folder.Path, top) && (folder.Deep || folder.Path.Length > top.Length)), path => Change(top, path), log))];
    }

    private static bool Lies(string path, string folder) => path.Equals(folder, StringComparison.OrdinalIgnoreCase) || Below(folder, path) != null;

    // Path is null when Windows could not tell what has changed.
    private void Change(string top, string? path)
    {
        var all = watched.Where(folder => folder.Hold && !folder.IsList && (path == null ? Lies(folder.Path, top)
            : Below(folder.Path, path) is { } below && (folder.Deep || below.IndexOfAny(['\\', '/']) < 0)));
        lock (gate) foreach (var source in all.Select(folder => folder.Source).Distinct()) turns.Changed(source, Now);
    }

    private static string? Below(string folder, string path) =>
        Path.GetRelativePath(folder, path) is var below && (below is "." or ".." || below.StartsWith(@"..\", StringComparison.Ordinal) || Path.IsPathRooted(below)) ? null : below;

    // The lists of the launchers against how they were the last time. All: also those on drives that can leave, which may sleep otherwise.
    private void ReadLists(bool all)
    {
        read = Now;
        bool first = states == null;
        states ??= new(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in watched.Where(folder => folder.IsList && (all || folder.Hold))) Compare(folder.Source, $"{folder.Path}|{folder.Pattern}", State(folder));
        foreach (var (source, state) in lists?.Invoke() ?? []) Compare(source, "", state);

        void Compare(string source, string place, string? state)
        {
            // Not to be read right now. That says nothing.
            if (state == null) return;
            var key = $"{source}|{place}";
            bool same = states!.TryGetValue(key, out var old) ? old == state : first;
            states[key] = state;
            if (!same) lock (gate) turns.Changed(source, Now);
        }
    }

    private static string? State(WatchedFolder folder)
    {
        try
        {
            // Windows keeps an old size and date in the list of a folder while a program has the file open, so one that is known by name is asked itself.
            FileInfo[] files = folder.Pattern.Contains('*') ? Directory.Exists(folder.Path) ? new DirectoryInfo(folder.Path).GetFiles(folder.Pattern) : [] : [new(Path.Combine(folder.Path, folder.Pattern))];
            return string.Join('|', files.Where(file => file.Exists).OrderBy(file => file.Name, StringComparer.Ordinal).Select(file => $"{file.Name}*{file.Length}*{file.LastWriteTimeUtc.Ticks}"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // The folders are let go of within a moment, so the end of Sofaro does not wait for it.
    public void Dispose() => Stop();

    // One folder. After an error that is no overflow Windows never says anything again, so it is made anew.
    private sealed class Watcher(string folder, bool deep, Action<string?> change, Action<string>? log) : IDisposable
    {
        private FileSystemWatcher? inner;
        private long again; // When to try again.
        private bool said;
        private volatile bool dead;

        // For the loop. A folder that is not there, or is gone since, is tried again after a while.
        internal void Check()
        {
            if (dead)
            {
                dead = false;
                inner?.Dispose();
                inner = null;
            }
            if (inner != null || Now < again) return;
            bool late = again > 0;
            again = Now + DeadAgain;
            FileSystemWatcher? made = null;
            try
            {
                if (!Directory.Exists(folder)) return;
                made = new(folder)
                {
                    // Only names: a game that is played or a log that grows is no news.
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, IncludeSubdirectories = deep, InternalBufferSize = 64 << 10
                };
                made.Created += (_, e) => change(e.FullPath);
                made.Deleted += (_, e) => change(e.FullPath);
                made.Renamed += (_, e) =>
                {
                    change(e.OldFullPath);
                    change(e.FullPath);
                };
                made.Error += (_, e) =>
                {
                    // Too much at once. The watcher lives on, but nobody knows what it did not say.
                    change(null);
                    if (e.GetException() is InternalBufferOverflowException) return;
                    dead = true;
                };
                made.EnableRaisingEvents = true;
                inner = made;
                // Nobody watched for a while.
                if (late) change(null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                made?.Dispose();
                // Once, not every minute.
                if (!said) log?.Invoke($"A folder with games cannot be watched ({error.GetType().Name}).");
                said = true;
            }
        }

        public void Dispose() => inner?.Dispose();
    }
}
