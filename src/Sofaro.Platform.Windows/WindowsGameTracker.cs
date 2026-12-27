using System.ComponentModel;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>Poll on the owning thread. No worker survives Detach, and closing a job leaves its games alone.</summary>
public sealed class WindowsGameTracker : IGameTracker, IDisposable
{
    private readonly bool notifications;
    private readonly Func<int[]>? finalMembers;
    private readonly Dictionary<int, GameProcess> tracked = [];
    // Browsers, launchers and the like that the game opened. They are watched, but they are not the game.
    private readonly Dictionary<int, (GameProcess Process, string Path, bool Launcher)> others = [];
    private readonly BesideGame beside;
    private readonly HashSet<ProcessKey> sure = [];
    private WindowsJob? job;
    private Game? game;
    private ProcessKey? starter, first, gone;
    private DateTimeOffset earliest;
    private GameEnd? lastExit;
    private long nextCount, nextSearch;
    private bool outsideJob, looked;
    private Task<bool>? hasSteam; // Looked for beside the start: a large folder or a slow drive must not hold the picture at the end.
    private int? steam; // The one that was open before the game, while it may start the game again.
    private Observation snapshot = new([]);
    internal bool SawExitMessage { get; private set; }
    internal int SafetyCounts { get; private set; }

    public WindowsGameTracker() : this(true) { }

    internal WindowsGameTracker(bool notifications, Func<int[]>? finalMembers = null, TimeSpan? comeBack = null)
    {
        beside = new(comeBack);
        this.notifications = notifications;
        this.finalMembers = finalMembers;
    }

    /// <summary>The game is over, but its launcher runs and can start it again. Live then names the last process of the
    /// game, which has ended: nothing of the launcher can be mistaken for the game.</summary>
    public bool Waiting { get; private set; }

    /// <summary>What is the game itself for certain, wherever its file lies: the program Sofaro started, and one that its launcher
    /// started again. A program that the game opened, an editor for example, is followed too, but it is not in here.</summary>
    public ProcessKey[] Itself => [.. tracked.Values.Select(p => p.Key).Where(sure.Contains)];

    /// <summary>The player does not want to wait. The next Poll reports the end. False when there is no wait.</summary>
    public bool EndWait()
    {
        looked = true; // The player ends the game. An end that was ordered is no question to Steam.
        if (!Waiting || !beside.Stop()) return false;
        Waiting = false;
        snapshot = new([], lastExit, first);
        return true;
    }

    public Game Resolve(Game game)
    {
        try
        {
            var full = Path.GetFullPath(game.InstallFolder);
            return game with { InstallFolder = full, RealFolder = game.RealFolder ?? FolderPath.Real(full) };
        }
        catch (Exception error) when (error is ArgumentException or IOException) { return game; } // Start reports it
    }

    // Whether it is open already, for example an emulator that was started outside of Sofaro. Only while nothing is followed. Start looks again by itself.
    public bool RunsAlready(Game definition)
    {
        Detach();
        try
        {
            game = Resolve(definition);
            return game.RealFolder != null && FindMatches().Length != 0;
        }
        catch (Exception error) when (error is Win32Exception or ArgumentException or IOException or UnauthorizedAccessException) { return false; }
        finally { Detach(); }
    }

    public ProcessKey? Start(Game definition)
    {
        Detach();
        try
        {
            game = Resolve(definition);
            if (game.RealFolder == null) throw new ArgumentException($"Not a valid install folder: {game.InstallFolder}");
            // A non-empty baseline refuses the whole launch. No existing match can be claimed later.
            var baseline = FindMatches();
            if (baseline.Length != 0) return definition.Joins ? Join(baseline) : null;
            job = new WindowsJob(notifications);
            var made = job.CreateSuspended(game);
            var root = GameProcess.Own(made.Pid, WindowsJob.Resume(made));
            starter = root.Key;
            earliest = starter.Created;
            if (!game.ViaLauncher && !Excluded(game, game.Executable))
            {
                sure.Add(root.Key);
                Track(root);
            }
            else root.Dispose();
            nextCount = Environment.TickCount64 + 1000;
            var folder = game.InstallFolder;
            hasSteam = game.ViaLauncher ? null : Task.Run(() => BesideGame.HasSteam(folder));
            snapshot = new(Keys(), FirstSeen: first);
            return starter;
        }
        catch (Exception error) when (error is Win32Exception or ArgumentException or IOException or UnauthorizedAccessException)
        {
            Detach();
            throw new IOException(error.Message, error);
        }
    }

    // It is open already. Started once more it shows its window and ends again, as Discord does. Not in a job: it belongs to the player.
    private ProcessKey? Join(ProcessKey[] open)
    {
        foreach (var key in open) Adopt(key);
        if (first == null) return null;
        using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(game!.Executable, game.Arguments) { UseShellExecute = false, WorkingDirectory = game.InstallFolder })) { }
        snapshot = new(Keys(), FirstSeen: first);
        return first;
    }

    public ProcessKey[] Recover(OpenSession saved)
    {
        Detach();
        var definition = Resolve(new(saved.GameId, "", [], saved.InstallFolder, saved.ProcessName,
            saved.ViaLauncher, saved.Exclude, saved.RealFolder));
        var same = new List<ProcessKey>();
        // The first process of the game comes first. It says whether the entry itself is a browser or a launcher.
        foreach (var key in saved.Processes.OrderBy(p => p.Created))
        {
            var process = GameProcess.Open(key.Pid);
            if (process == null) continue;
            if (process.Key != key || process.End() != null)
            {
                process.Dispose();
                continue;
            }
            var path = process.Image();
            var excluded = path != null && Excluded(definition, path);
            if (!saved.ViaLauncher && !excluded && path != null)
            {
                if (key.Created == (saved.Started ?? key.Created)) definition = definition with { Executable = path };
                if (BesideGame.Of(definition, path) != Role.Game)
                {
                    process.Dispose();
                    continue;
                }
            }
            if (saved.Started == null && (saved.ViaLauncher || excluded))
            {
                starter = key;
                process.Dispose();
            }
            else if (excluded || (saved.ViaLauncher && (path == null || !Matches(definition, path))))
            {
                process.Dispose();
                continue;
            }
            else Track(process);
            same.Add(key);
        }
        game = definition;
        earliest = starter?.Created ?? saved.Started ?? saved.Requested;
        if (same.Count == 0)
        {
            foreach (var key in FindMatches()) Adopt(key);
            same.AddRange(Keys());
        }
        snapshot = new(Keys(), FirstSeen: first);
        return [.. same.OrderBy(p => p.Pid)];
    }

    public Observation Poll(bool fresh = false)
    {
        if (snapshot.End != null) return snapshot;
        if (fresh) nextCount = nextSearch = 0;
        var now = Environment.TickCount64;
        if (job != null)
        {
            var message = job.Drain(out var exit);
            SawExitMessage |= exit;
            var safety = now >= nextCount;
            if (safety)
            {
                nextCount = now + 1000;
                SafetyCounts++;
            }
            if (message || safety) Inspect(job.ProcessIds());
            else if (first != null && !outsideJob) return snapshot;
        }

        // Keep the verified handles until discovery finishes, even for an exited parent.
        // A handover must overlap the session. A later launch is never part of this run.
        var ended = new List<int>();
        foreach (var process in tracked.Values)
        {
            if (process.End() is not { } end) continue;
            if (lastExit == null || lastExit.At < end.At)
            {
                lastExit = end;
                gone = process.Key;
            }
            ended.Add(process.Key.Pid);
        }
        if (game != null && (now >= nextSearch || ended.Count > 0))
        {
            foreach (var key in FindMatches()) outsideJob |= Adopt(key);
            // Job-only polling can sleep until the next safety count. Keep the two
            // schedules aligned so a slightly earlier count cannot skip a whole scan.
            nextSearch = first == null ? now + 250 :
                job != null && !outsideJob ? nextCount : now + 1000;
        }

        foreach (var pid in ended)
        {
            tracked[pid].Dispose();
            tracked.Remove(pid);
        }

        if (tracked.Count == 0 && first != null && lastExit != null && !looked) AskSteam();
        // Also while the game runs: the rule has to know how long it did.
        var state = first == null ? RunState.Runs : Look(now);
        if (lastExit != null && state == RunState.Ended && job != null)
        {
            // An exit and a child creation can race the first list. A positive count can also
            // be stale for ~32 ms. Re-read membership and trust signalled handles over counts.
            var members = finalMembers ?? job.ProcessIds;
            var ids = members();
            if (ids.Length > 0)
            {
                Thread.Sleep(40);
                ids = members();
            }
            Inspect(ids);
        }

        Waiting = lastExit != null && Look(now) == RunState.Waits;
        foreach (var pid in others.Where(p => p.Value.Process.End() != null).Select(p => p.Key).ToArray())
        {
            others[pid].Process.Dispose();
            others.Remove(pid);
        }
        snapshot = Waiting ? new([gone!], FirstSeen: first) : new(Keys(), tracked.Count == 0 ? lastExit : null, first);
        return snapshot;
    }

    private RunState Look(long now) =>
        beside.Look(tracked.Count > 0, others.Values.Any(p => p.Launcher && p.Process.End() == null), now);

    private ProcessKey[] Keys() => tracked.Values.Select(p => p.Key).OrderBy(p => p.Pid).ToArray();

    // Steam ran long before the game, so it is not in its job. Only after a run that was over at once is it looked for, or every
    // quit would wait as long as Steam is open. A crash asks nobody: its codes lie far below -1, which many games simply return.
    private void AskSteam()
    {
        looked = true;
        // Not known in time, or a session from before a restart of Sofaro: then the end is the end.
        if (hasSteam is not { IsCompletedSuccessfully: true, Result: true } || lastExit!.ExitCode < -1 || lastExit.At - first!.Created > BesideGame.AtOnce) return;
        foreach (var (pid, _) in GameProcess.Snapshot())
        {
            if (pid == 0 || others.ContainsKey(pid)) continue;
            var process = GameProcess.Open(pid);
            if (process?.Image() is { } path && Path.GetFileName(path).Equals("steam.exe", StringComparison.OrdinalIgnoreCase) && process.Key.Created < first.Created &&
                process.End() == null && !Matches(game!, path))
            {
                others.Add(pid, (process, path, true));
                steam = pid;
                beside.Soon();
                return;
            }
            process?.Dispose();
        }
    }

    private void Track(GameProcess process)
    {
        // The game is back. From now on that Steam says nothing about it any more.
        if (steam is { } open && others.Remove(open, out var done)) done.Process.Dispose();
        steam = null;
        tracked.Add(process.Key.Pid, process);
        if (first == null || process.Key.Created < first.Created) first = process.Key;
    }

    private bool Adopt(ProcessKey key)
    {
        var process = GameProcess.Open(key.Pid);
        if (process?.Key == key && process.End() == null)
        {
            Track(process);
            return true;
        }
        process?.Dispose();
        return false;
    }

    // Ask for the ends only now that the candidate exists: a game that still runs overlaps it, and
    // the end of one that does not tells whether the candidate came later.
    private bool Overlaps(ProcessKey key) => tracked.Count == 0
        ? lastExit == null || key.Created <= lastExit.At
        : tracked.Values.Any(p => p.End() is not { } end || key.Created <= end.At);

    // Part of the run: beside the game, or the game that its launcher started again.
    private bool Belongs(ProcessKey key, string path)
    {
        if (!Matches(game!, path) && BesideGame.Helper(path, others.Values.Select(p => p.Path))) return false;
        if (Overlaps(key)) return true;
        var launchers = others.Values.Where(p => p.Launcher && key.Created >= p.Process.Key.Created &&
            (p.Process.End() is not { } end || key.Created <= end.At)).Select(p => p.Path).ToArray();
        var exit = tracked.Values.Select(p => p.End()?.At).Append(lastExit?.At).Max();
        bool back = exit is { } at && beside.CameBack(game!, path, key.Created, at, launchers);
        // Steam can start any other program in these seconds. It is followed, but only the program of the game itself is certain.
        if (back && string.Equals(Path.GetFileName(path), Path.GetFileName(game!.Executable), StringComparison.OrdinalIgnoreCase)) sure.Add(key);
        return back;
    }

    private void Inspect(int[] ids)
    {
        List<(GameProcess Process, string Path)> found = [];
        foreach (var pid in ids)
        {
            if (tracked.ContainsKey(pid) || others.ContainsKey(pid)) continue;
            var process = GameProcess.Open(pid);
            if (process == null) continue;
            if (process.Key != starter && process.In(job!) && process.End() == null &&
                process.Image() is { } path && !Foreign(process, path) && (game!.ViaLauncher ? Matches(game, path) : !Excluded(game, path)) &&
                !Aside(process, path))
                found.Add((process, path));
            else if (!others.ContainsKey(pid)) process.Dispose();
        }
        // Only now all other programs are known, whatever the order of the list.
        foreach (var (process, path) in found)
        {
            if (Belongs(process.Key, path)) Track(process);
            else process.Dispose();
        }
    }

    // Takes over the process when it is a program that the game only opened.
    private bool Aside(GameProcess process, string path)
    {
        var role = BesideGame.Of(game!, path);
        if (role == Role.Game) return false;
        others.Add(process.Key.Pid, (process, path, role == Role.Launcher));
        return true;
    }

    private ProcessKey[] FindMatches()
    {
        var found = new List<(ProcessKey Key, string Path)>();
        var beforeSnapshot = DateTimeOffset.UtcNow;
        foreach (var (pid, parent) in GameProcess.Snapshot())
        {
            if (pid == 0 || tracked.ContainsKey(pid) || others.ContainsKey(pid)) continue;
            var process = GameProcess.Open(pid);
            if (process == null) continue;
            if (process.Key == starter || process.Key.Created < earliest || process.Image() is not { } path || Foreign(process, path))
            {
                process.Dispose();
                continue;
            }

            // The snapshot only supplies the parent PID. Check the child's creation time
            // against both the snapshot and the lifetime of the parent we actually opened.
            var owner = tracked.GetValueOrDefault(parent) ?? (others.TryGetValue(parent, out var opened) && opened.Launcher ? opened.Process : null);
            var child = !game!.ViaLauncher && process.Key.Created <= beforeSnapshot &&
                owner != null && process.Key.Created >= owner.Key.Created &&
                (owner.End() is not { } exit || process.Key.Created <= exit.At);
            var wanted = (child ? !Excluded(game, path) : Matches(game, path)) && process.End() == null;
            if (wanted && Aside(process, path)) continue;
            if (wanted) found.Add((process.Key, path));
            process.Dispose();
        }
        return [.. found.Where(p => Belongs(p.Key, p.Path)).Select(p => p.Key)];
    }

    internal static bool Matches(Game game, string path)
    {
        if (Excluded(game, path)) return false;
        return Inside(game.InstallFolder, path) || (game.RealFolder is { } real && Inside(real, path)) ||
            string.Equals(Path.GetFileName(path), game.ProcessName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(path), game.ProcessName, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Inside(string folder, string path) => path.StartsWith(
        Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar,
        StringComparison.OrdinalIgnoreCase);

    // An app is the browser with our folder. When it closes, Edge can start itself once more, hidden and with the folder of the player ("startup boost").
    // That one stays until the PC is turned off. The other processes of the app end with the one that has the folder.
    private bool Foreign(GameProcess process, string path) => WebApps.Of(game!.Id) is { } app && app != WebApps.Discord &&
        Path.GetFileName(path).Equals(WebApps.Browser, StringComparison.OrdinalIgnoreCase) &&
        process.CommandLine()?.Replace('/', '\\').Contains(game.InstallFolder, StringComparison.OrdinalIgnoreCase) == false;

    private static bool Excluded(Game game, string path)
    {
        var name = Path.GetFileName(path);
        return (name.StartsWith("UnityCrashHandler", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) ||
            game.Exclude?.Contains(name, StringComparer.OrdinalIgnoreCase) == true;
    }

    public void Detach()
    {
        foreach (var process in tracked.Values) process.Dispose();
        tracked.Clear();
        foreach (var other in others.Values) other.Process.Dispose();
        others.Clear();
        sure.Clear();
        beside.Reset();
        Waiting = false;
        job?.Dispose();
        job = null;
        game = null;
        starter = first = gone = null;
        earliest = default;
        lastExit = null;
        snapshot = new([]);
        SawExitMessage = outsideJob = looked = false;
        hasSteam = null;
        steam = null;
        SafetyCounts = 0;
        nextSearch = 0;
    }

    public void Dispose() => Detach();
}
