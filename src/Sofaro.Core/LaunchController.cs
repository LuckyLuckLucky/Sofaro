namespace Sofaro.Core;

/// <summary>Single-threaded. Tick drives tracking. Screen reports observed focus, list and button state.</summary>
public sealed class LaunchController(IGameTracker tracker, ISessionJournal journal, TimeProvider clock)
{
    private OpenSession session = null!;
    private DateTimeOffset returning, nextLoad;
    private DateTimeOffset lastActivation;
    private DateTimeOffset? attentionAt, looked;
    private bool pending, needsSave;
    private bool taken; // The session was started by an earlier Sofaro.
    private readonly List<(DateTimeOffset From, DateTimeOffset To)> slept = []; // Before the game was seen.
    private string? delay;
    private DateTimeOffset Now => clock.GetUtcNow();
    private bool Asking => session.Slow is [.., { Kept: null }];
    // Each answer buys a full minute, however long the player took for it.
    private DateTimeOffset Deadline => (session.Slow?.LastOrDefault()?.Kept ?? session.Requested).AddSeconds(60);

    // For the next game. Null: the first one.
    public string? Profile { get; set; }

    public LaunchState State { get; private set; } = LaunchState.Browsing;
    public int FocusAttempt { get; private set; }
    public InputMode Input { get; private set; } = InputMode.Enabled;
    public Selection? Restore => State is LaunchState.Returning or LaunchState.ReturnWaiting ? session.Selection : null;
    // Where the running game was started, and whether an earlier Sofaro did that.
    public Selection? Playing => State is LaunchState.Running or LaunchState.Recovered ? session.Selection : null;
    public bool Found => Playing != null && taken;
    public string? Reason { get; private set; }
    // The processes of the running game, as last seen.
    public ProcessKey[] Live => State is LaunchState.Running or LaunchState.Recovered ? session.Processes : [];

    // Since when the running game plays, as far as anybody knows.
    public DateTimeOffset? Since => State is LaunchState.Running or LaunchState.Recovered ? session.Started ?? session.Requested : null;

    // The id of the last session, also after its end.
    public string? LastApp => session?.GameId;

    // How long the last game ran, also when an earlier Sofaro started it. Null while it still runs.
    public TimeSpan? Ran => session?.End is { } end ? end.At - (session.Started ?? session.Requested) : null;

    // What the session knows about the running game, also after a restart of Sofaro. It can no longer be started with this.
    public Game? LiveGame => State is LaunchState.Running or LaunchState.Recovered
        ? new(session.GameId, "", [], session.InstallFolder, session.ProcessName, session.ViaLauncher, session.Exclude, session.RealFolder) : null;

    public void Launch(Game game, Selection selection)
    {
        if (State != LaunchState.Browsing) return;
        if (pending) Persist(save: false);
        Recover();
        if (State != LaunchState.Browsing) return;
        if (pending)
        {
            CannotWrite();
            return;
        }

        game = tracker.Resolve(game);
        taken = false;
        looked = null;
        slept.Clear();
        session = new(Guid.NewGuid(), game.Id, selection, Now, game.InstallFolder, game.ProcessName, [],
            ViaLauncher: game.ViaLauncher, Exclude: game.Exclude, RealFolder: game.RealFolder) { Profile = Profile };
        // Saved before the start: if we die in between, the running game is found again by folder or name.
        try { journal.Save(session); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CannotWrite();
            return;
        }
        Persist(save: false);
        ProcessKey? starter;
        try { starter = tracker.Start(game); }
        catch (IOException error)
        {
            Failed(LaunchState.StartFailed, ExitReasons.NotStarted(error), error.Message);
            return;
        }
        if (starter == null)
        {
            Failed(LaunchState.AlreadyRunning, "This game is already running. Close it first.", "already running");
            return;
        }
        State = LaunchState.Launching;
        Input = InputMode.Ignored;
        session = session with { Processes = [starter] };
        Persist();
    }

    private void CannotWrite()
    {
        State = LaunchState.StartFailed;
        Reason = "Sofaro cannot write its files, so no game is started.";
        Input = InputMode.WaitForRelease;
    }

    // Keep the latest facts together. Retry from the first unfinished write without replaying UI transitions.
    private void Persist(bool save = true)
    {
        pending = true;
        needsSave |= save;
        nextLoad = Now.AddSeconds(1);
        try
        {
            if (needsSave) journal.Save(session);
            needsSave = false;
            LogSaved();
            if (session.Returned is { } result &&
                !journal.Complete(session, result.Usable, result.ReturnMs, result.Cause)) return;
            if (session.Failure != null || session.Returned != null) journal.Clear();
            pending = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Even Clear can be locked by a backup. Keep the session and try again on Tick.
        }
    }

    // open.json is written first, then the daily log. After an interruption this adds just the missing events.
    private void LogSaved()
    {
        var before = session with { End = null };
        journal.LogOnce(before, "request", session.Requested);
        for (var i = 0; i < session.Slow?.Length; i++)
        {
            var round = i == 0 ? "" : $" {i + 1}";
            journal.LogOnce(before, "slow start" + round, session.Slow[i].Asked);
            if (session.Slow[i].Kept is { } kept) journal.LogOnce(before, "keep waiting" + round, kept);
        }
        if (session.Started is { } started) journal.LogOnce(before, "game seen", started);
        if (session.MatchedAt is { } matched) journal.LogOnce(before, "recovered by match", matched);
        if (session.RecoveredAt is { } recovered) journal.LogOnce(before, "recovered", recovered);
        if (session.Failure is { } failure) journal.LogOnce(before, failure.Event, failure.At, failure.Cause);
        if (session.End is { } end) journal.LogOnce(session, "end", end.At, end.Estimated ? "end estimated" : null);
        if (session.WaitingAt is { } waiting) journal.LogOnce(session, "return waiting", waiting, "focus refused");
    }

    // The player reads the reason, the log gets the cause in the words of the system.
    private void Failed(LaunchState state, string reason, string cause)
    {
        tracker.Detach();
        State = state;
        Reason = reason;
        Input = InputMode.WaitForRelease;
        CloseUnseen("start failed", cause);
    }

    // A game nobody saw gets a log entry but no session record.
    private void CloseUnseen(string name, string cause)
    {
        session = session with { Failure = new(Now, name, cause) };
        Persist();
    }

    private void AskToWait()
    {
        if (!Asking)
        {
            session = session with { Slow = [.. session.Slow ?? [], new(Now)] };
            Persist();
        }
        if (State == LaunchState.StartSlow) return;
        State = LaunchState.StartSlow;
        Input = InputMode.WaitForRelease;
    }

    /// <summary>Looks for the same game for another 60 s from now. Never starts it again.</summary>
    public void KeepWaiting()
    {
        if (State != LaunchState.StartSlow) return;
        session = session with { Slow = [.. session.Slow![..^1], session.Slow[^1] with { Kept = Now }] };
        State = LaunchState.Launching;
        Input = InputMode.Ignored;
        Persist();
    }

    /// <summary>Stops watching and goes back to the list. The launcher and a late game are left alone.</summary>
    public void StopWaiting()
    {
        if (State == LaunchState.StartSlow) Leave();
    }

    /// <summary>The same before anybody was asked. Once the game was seen there is nothing to stop any more.</summary>
    public void LetGo()
    {
        if (State == LaunchState.Launching && session.Started == null) Leave();
    }

    /// <summary>Stops following a program that stays open behind Sofaro, like Discord. For the player it is over.</summary>
    public void Release()
    {
        if (State is LaunchState.Running or LaunchState.Recovered) BeginReturn(new(Now, null, Estimated: true));
    }

    private void Leave()
    {
        var before = State;
        Observe(tracker.Poll(fresh: true), overdue: false);
        if (State != before) return;
        tracker.Detach();
        State = LaunchState.Browsing;
        Input = InputMode.Enabled;
        CloseUnseen("start failed", "stop waiting");
    }

    public void Dismiss()
    {
        if (State is not (LaunchState.StartFailed or LaunchState.AlreadyRunning)) return;
        State = LaunchState.Browsing;
        Reason = null;
        Input = InputMode.Enabled;
    }

    public void Recover()
    {
        // A session that is only cleared leaves us browsing. An older one may be waiting behind it.
        while (State == LaunchState.Browsing && !pending && journal.Load() is { } saved) Recover(saved);
        nextLoad = Now.AddSeconds(1);
    }

    private void Recover(OpenSession saved)
    {
        session = saved;
        taken = true;
        looked = null; // While Sofaro was away the game went on.
        slept.Clear();
        Persist(save: false);
        if (saved.Failure != null || saved.Returned != null) return;
        Input = InputMode.Ignored;
        if (saved.End is { } end)
        {
            BeginReturn(end);
            return;
        }
        var overdue = Now >= Deadline;
        var live = tracker.Recover(saved);
        var same = live.Intersect(saved.Processes).ToArray();
        // A surviving launcher is not the game. Search once before deciding whether
        // an expired first request was interrupted, even if the starter is still there.
        if (same.Length > 0 && saved.ViaLauncher && saved.Started == null)
        {
            var sample = tracker.Poll(fresh: true);
            if (sample.FirstSeen != null || sample.Live.Length > 0 || sample.End != null)
            {
                Observe(sample, overdue);
                return;
            }
            live = same = [];
        }
        if (same.Length > 0)
        {
            session = saved with { Processes = same, RecoveredAt = saved.RecoveredAt ?? Now };
            State = LaunchState.Recovered;
            Persist();
        }
        else if (live.Length > 0)
        {
            // The game restarted itself or a launcher handed over while we were gone.
            session = saved with { Processes = live, Started = saved.Started ?? live.Min(p => p.Created),
                MatchedAt = saved.MatchedAt ?? Now };
            State = LaunchState.Recovered;
            Persist();
        }
        else if (saved.Started != null || (saved.Processes.Length > 0 && !saved.ViaLauncher && saved.Slow is not { Length: > 0 }))
            BeginReturn(new(Now, null, Estimated: true));
        else if (Asking || (overdue && saved.Slow is { Length: > 0 })) AskToWait();
        else if (!overdue) State = LaunchState.Launching;
        else
        {
            tracker.Detach();
            Input = InputMode.Enabled;
            CloseUnseen("start interrupted", "game not seen");
        }
    }

    // A game may run that nobody has found yet: the note about it could not be read.
    public bool Unsure => journal.Locked;

    public void Tick()
    {
        if (Now >= nextLoad)
        {
            if (pending) Persist(save: false);
            else if (State == LaunchState.Browsing && journal.Locked) Recover();
        }
        if (State is not (LaunchState.Launching or LaunchState.StartSlow or LaunchState.Recovered or LaunchState.Running)) return;
        // Ask only after a complete search made at or after the deadline.
        var overdue = session.Started == null && !Asking && Now >= Deadline;
        Slept();
        Observe(tracker.Poll(overdue), overdue);
        if (State is LaunchState.Running or LaunchState.Recovered && !(Now - session.Seen < TimeSpan.FromMinutes(1))) StillRunning();
    }

    // Sofaro looks many times a second. A gap of minutes means that the PC slept, and that is no play time.
    private void Slept()
    {
        var now = Now;
        if (looked is { } before && now - before > TimeSpan.FromMinutes(2))
        {
            // Whether the game was there already shows only when it is seen: its process says since when.
            if (session.Started == null) slept.Add((before, now));
            else session = session with { AwayMs = session.AwayMs + (now - before).TotalMilliseconds, Seen = null, SeenBeforeSleep = before };
        }
        looked = now;
    }

    // Only the sleep after the start of the game is taken off its time.
    private double SleptSince(DateTimeOffset started) =>
        slept.Sum(gap => Math.Max(0, (gap.To - (gap.From > started ? gap.From : started)).TotalMilliseconds));

    /// <summary>Notes that the game runs now. Call it before Windows is told to shut down: the end is then never seen.</summary>
    public void StillRunning()
    {
        if (State is not (LaunchState.Running or LaunchState.Recovered)) return;
        session = session with { Seen = Now };
        Persist();
    }

    private void Observe(Observation sample, bool overdue)
    {
        var first = sample.FirstSeen ?? sample.Live.MinBy(p => p.Created);
        if (session.Started == null)
        {
            if (first == null && sample.End == null)
            {
                if (overdue || Asking) AskToWait();
                else State = LaunchState.Launching;
                return;
            }
            Input = InputMode.Ignored;
            var started = first?.Created ?? session.Requested;
            var processes = sample.Live.Length == 0 && first != null ? [first] : sample.Live;
            session = session with { Started = started, Processes = processes, AwayMs = SleptSince(started) };
            Persist();
        }
        State = LaunchState.Running;
        if (sample.Live.Length == 0)
        {
            BeginReturn(sample.End ?? new(Now, null, Estimated: true));
            return;
        }
        if (!session.Processes.SequenceEqual(sample.Live))
        {
            session = session with { Processes = sample.Live };
            Persist();
        }
    }

    private void BeginReturn(GameEnd end)
    {
        tracker.Detach();
        returning = Now;
        FocusAttempt = 0;
        attentionAt = null;
        delay = returning - end.At > TimeSpan.FromSeconds(2) ? "end detection" : null;
        State = session.WaitingAt == null ? LaunchState.Returning : LaunchState.ReturnWaiting;
        if (session.End != null) return;
        session = session with { End = end };
        Persist();
    }

    /// <summary>Execute the returned request once. Report actual foreground ownership on the next call.</summary>
    public FocusRequest Screen(bool focused, bool restored, bool released, bool overlay = false)
    {
        if (State is LaunchState.StartSlow or LaunchState.StartFailed or LaunchState.AlreadyRunning)
        {
            if (!focused) Input = InputMode.WaitForRelease;
            else if (released) Input = InputMode.Enabled;
        }
        if (Restore == null) return FocusRequest.None;
        if (focused) attentionAt = null;
        var now = Now;
        Input = InputMode.Ignored;
        if (!focused && !(overlay && State == LaunchState.ReturnWaiting))
        {
            delay ??= "waiting for focus";
            if (State == LaunchState.ReturnWaiting || now - returning < TimeSpan.FromMilliseconds(250))
                return FocusRequest.None;
            if (FocusAttempt is > 0 and < 3 && now - lastActivation < TimeSpan.FromMilliseconds(100))
                return FocusRequest.None;
            attentionAt ??= now.AddMilliseconds(500);
            if (now < attentionAt)
            {
                if (FocusAttempt >= 3) return FocusRequest.None;
                lastActivation = now;
                FocusAttempt++;
                return FocusRequest.Activate;
            }
            State = LaunchState.ReturnWaiting;
            delay = "focus refused";
            session = session with { WaitingAt = session.WaitingAt ?? now };
            pending = needsSave = true;
            nextLoad = now;
            return FocusRequest.Attention;
        }
        if (!restored || !released)
        {
            if (restored) Input = InputMode.WaitForRelease;
            if (State != LaunchState.ReturnWaiting && delay != "end detection")
                delay = restored ? "buttons held" : "list restore";
            return FocusRequest.None;
        }

        var elapsed = Math.Max(0, (now - session.End!.At).TotalMilliseconds);
        var cause = session.WaitingAt != null ? "focus refused" :
            elapsed > 2000 ? delay ?? "late screen update" : null;
        session = session with { Returned = new(now, elapsed, cause) };
        State = LaunchState.Browsing;
        Input = InputMode.Enabled;
        // The measured moment is this one, so no disk may stand between it and the player. The next Tick writes.
        pending = needsSave = true;
        nextLoad = now;
        return FocusRequest.None;
    }
}
