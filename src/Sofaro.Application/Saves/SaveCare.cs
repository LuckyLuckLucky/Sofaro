using System.Collections.Concurrent;
using Sofaro.Core;

namespace Sofaro.Application.Saves;

// Between playing and the backups. The shell says when a game starts and ends, everything slow happens on a worker.
// Find gives a game of the library by its id, also by the old id of a joined one. It is called on the worker.
public sealed class SaveCare(SaveBackups backups, Func<string, SaveGame?> find) : IDisposable
{
    // From the settings. 0: all of them.
    public int Newest { set => backups.Newest = value; }

    // The id a game has now, for one that was joined into another. Asked at a start, on its thread.
    public Func<string, string>? Resolve { get; init; }

    // The second copy of all backups, in a folder of the player.
    public bool Mirrors => backups.Mirror != null;
    public string? CopiesTo => backups.Mirror?.Folder;
    public MirrorResult? Copies => copies;
    public bool Copying => copying;
    private volatile MirrorResult? copies;
    private volatile bool copying;

    // False: it could not be saved. Everything that is there already is copied behind the screen.
    public bool CopyTo(string? folder)
    {
        if (backups.Mirror?.Choose(folder) != true) return false;
        copies = null;
        CatchUp();
        return true;
    }

    // After the backups, because those come first. One that is cut off by a game goes on after it.
    private void Mirror(CancellationToken stop)
    {
        if (backups.Mirror is not { Folder: not null } mirror) return;
        copying = true;
        try
        {
            var result = mirror.Run(stop);
            copies = result;
            if (result.State is MirrorState.Fine or MirrorState.Off) return;
            Log?.Invoke($"Copies of the backups: {result.State}, {result.Left} left");
            Say(null, result.State switch
            {
                MirrorState.Away => "The folder for the copies of your backups is not there. The backups themselves are fine.",
                MirrorState.Full => "There is no room for the copies of your backups. The backups themselves are fine.",
                _ => "Some copies of your backups could not be written. The backups themselves are fine."
            });
        }
        finally { copying = false; }
    }

    private readonly SaveBackups backups = backups;
    private readonly Func<string, SaveGame?> find = find;
    private readonly SaveWorker worker = new();
    private readonly SaveLock turn = new();
    private readonly ConcurrentDictionary<string, SaveStatus?> known = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> read = new(StringComparer.Ordinal), waiting = new(StringComparer.Ordinal);
    private readonly HashSet<(string? Game, string Text)> said = [];
    private readonly Dictionary<string, (PlayedSession Last, int Tries)> tried = new(StringComparer.Ordinal); // Only used on the worker.
    private readonly Dictionary<string, PlayedSession> stood = new(StringComparer.Ordinal); // Still running after the long wait. Only used on the worker.
    private readonly HashSet<(string, string, bool)> lost = []; // Files the player was told about. Only used on the worker.
    private const int MostTries = 3, MostWaits = 8;
    private readonly Lock timing = new();
    private Timer? again;
    private int waits; // How often in a row it has already waited by itself. Guarded by timing, like the two below.
    private bool screenOpen, closed;
    private volatile Note? message;
    private volatile string? latest;
    private bool playing;
    private bool looked; // Only used on the worker.

    // Game is null when it is about none of them.
    private sealed record Note(string? Game, string Text);

    // Said once, not after every game. Gone with the next start, or when the backup of that game has worked.
    public string? Message => message?.Text;

    private const string DamagedNote = "A restore was cut off and its note is damaged, so no save is backed up. Open Saves in the options of a game to decide.";

    // Paths and texts of the system are not for the screen.
    public Action<string>? Log { get; init; }

    // A program that ends slowly, or a file that is locked for a moment, does not wait for the next session. Longer each time, up to ten minutes.
    internal TimeSpan Again { get; init; } = TimeSpan.FromSeconds(20);

    private void TryLater(CancellationToken stop)
    {
        lock (timing)
        {
            // Cut off by a start or the restore screen: their end looks after it.
            if (closed || screenOpen || stop.IsCancellationRequested || waits >= MostWaits) return;
            var wait = TimeSpan.FromTicks(Math.Min(Again.Ticks << waits++, TimeSpan.FromMinutes(10).Ticks));
            again ??= new(_ =>
            {
                lock (timing) if (!closed && !screenOpen && !playing) CatchUp();
            });
            again.Change(wait, Timeout.InfiniteTimeSpan);
        }
    }

    // Something new has happened, so the short waits begin again.
    private void Fresh(bool? screen = null)
    {
        lock (timing)
        {
            waits = 0;
            screenOpen = screen ?? screenOpen;
        }
    }

    // Once, at the start of Sofaro: restores that were cut off, and backups that a closed or crashed Sofaro still owes.
    public void Begin()
    {
        backups.Find ??= find;
        turn.Known(null); // Until somebody has looked.
        CatchUp();
    }

    // Again and again while the folder of the backups cannot be read, and after a start that cut this off.
    private void LookForCutRestores()
    {
        looked = false; // After an error the next round looks again.
        var open = backups.Open();
        bool read = open.All(cut => cut.Id != "");
        if (open.Any(cut => cut.Id != "" && cut.GameId == ""))
            Say(null, DamagedNote);
        bool all = true;
        // One game that cannot be looked up takes nothing away from what is known about the others.
        CutRestore Known(string id, string title)
        {
            try { return new(id, title, find(id) is { } game ? backups.EmulatorProgram(game) : null); }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                Log?.Invoke($"The game {id} of a restore that was cut off: {error}");
                all = false;
                return new(id, title, null, Unsure: true);
            }
        }
        turn.Known(!read ? null : [.. open.Select(cut => Known(cut.GameId, cut.Title))]);
        looked = read && all;
    }

    // Free: the game may start now, and a running backup makes room. It stays due.
    public (SaveGate Gate, string? Text) Start(Game game, bool confirmed = false)
    {
        // Only the yes to a question that was really asked, for this game, counts. Every other start begins from the first question.
        if (confirmed && asked is { } last && last.Game == game.Id) last.Yes.Add(last.Text);
        else asked = null;
        bool Yes(string text) => asked?.Yes.Contains(text) == true;
        (SaveGate Gate, string? Text) Asked((SaveGate Gate, string? Text) answer)
        {
            asked = answer.Gate == SaveGate.Ask ? new(game.Id, answer.Text!, asked?.Yes ?? []) : null;
            return answer;
        }
        var answer = turn.Start(game.Id, backups.EmulatorProgram(SaveGame.Of(game)), Yes, Resolve);
        if (answer.Gate != SaveGate.Free) return Asked(answer);
        if (turn.HasCuts && Beside(game, Yes) is { } held)
        {
            turn.Ended();
            // The question has stopped the backup of another game, and nobody else would start it again.
            CatchUp();
            return Asked(held);
        }
        asked = null;
        lock (timing) playing = true; // Before the interruption, or a round of the timer slips in between and runs beside the game.
        message = null;
        worker.Interrupt();
        return answer;
    }

    // Two entries can save in one folder, with or without the same program. That takes a look at the disk. There is hardly ever a restore
    // that was cut off, so nobody waits for this otherwise.
    private (SaveGate, string?)? Beside(Game game, Func<string, bool> yes)
    {
        worker.Interrupt();
        // A folder that cannot be read has no cut restores either. So it is asked whether it could be read.
        var look = worker.Run(_ => (Cut: backups.Cut(find(game.Id) ?? SaveGame.Of(game)), Read: backups.Open().All(cut => cut.Id != "")));
        bool answered;
        try { answered = look.Wait(Patience); }
        catch (AggregateException) { answered = false; }
        if (answered && look.Result.Cut is { GameId: not "" } cut)
            return (SaveGate.CutOffElsewhere, $"Restoring the save of {cut.Title} was cut off, and both games save in the same folder. Finish it or take it back first.");
        // About a damaged note the player was asked before (SaveLock).
        if (answered && look.Result.Read) return null;
        const string question = "Sofaro cannot check right now whether your save is complete.";
        return yes(question) ? null : (SaveGate.Ask, question);
    }

    // The question that was asked last, and those before it that the player has said yes to. Only used by Start, on its thread.
    private sealed record Question(string Game, string Text, HashSet<string> Yes);
    private Question? asked;

    // How long a start waits for the disk before it asks the player.
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(1.5);

    // Every frame. A game can also be found running, and a start can fail.
    public void Playing(bool now)
    {
        if (now == playing) return;
        lock (timing) playing = now;
        if (now)
        {
            turn.Playing();
            worker.Interrupt();
        }
        else
        {
            turn.Ended();
            Fresh();
            // What the start has cut off goes on, also when the game never appeared.
            CatchUp();
        }
    }

    // The game has ended. The note is on the disk when this returns, so whatever happens next, the backup is made some time.
    public void Ended(string gameId, PlayedSession session)
    {
        waiting[gameId] = true;
        latest = gameId;
        Fresh();
        if (!backups.Owe(gameId, session)) Say(gameId, "The save of the last game is not backed up yet, and that could not be noted. Leave Sofaro open for a moment.");
        // The next game can have started already. Then the backup waits for its end.
        if (!playing) CatchUp();
    }

    // "Back up now" over a running game that plays since then. That copy is an extra one: it never counts as the backup of a session, so nothing
    // that is due is over with it. Null: the game is not in the library now, or something else had to come first.
    public Task<BackupResult?> Now(string gameId, DateTimeOffset since) => worker.Run(stop =>
    {
        if (find(gameId) is not { } game) return null;
        var now = backups.Clock.GetUtcNow();
        var result = backups.Now(game, stop, new(since < now ? since : now, now));
        if (result.Outcome == BackupOutcome.Failed) Log?.Invoke($"Copy of {game.Id}: {result.Message}");
        return result;
    }).ContinueWith(done =>
    {
        if (done.Exception is { } error) Log?.Invoke($"Copy of {gameId}: {error}");
        return done.IsCompletedSuccessfully ? done.Result : null;
    }, TaskScheduler.Default);

    // Before something changes the files of a game that does not run, for example its mods. Kept like a backup of the player. Null: as above.
    public Task<BackupResult?> Before(string gameId) => worker.Run(stop =>
    {
        if (find(gameId) is not { } game) return null;
        var result = backups.Now(game, stop);
        if (result.Outcome is not (BackupOutcome.Stored or BackupOutcome.Unchanged)) Log?.Invoke($"Backup of {game.Id} before a change: {result.Outcome}. {result.Message}");
        return result;
    }).ContinueWith(done =>
    {
        if (done.Exception is { } error) Log?.Invoke($"Backup of {gameId} before a change: {error}");
        return done.IsCompletedSuccessfully ? done.Result : null;
    }, TaskScheduler.Default);

    // Everything that is due, the game that has just ended too. One that fails stays due, and the others still get their turn.
    private void CatchUp(bool anew = false) => _ = worker.Run(stop =>
    {
        if (anew) tried.Clear();
        bool later = false;
        if (!looked)
            try { LookForCutRestores(); }
            // The backups that are due do not wait for that.
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                turn.Known(null);
                Log?.Invoke($"Looking for restores that were cut off: {error}");
            }
        later |= !looked; // The folder can be held for a moment only, and perhaps nothing else ever brings the next round.
        // The game that was just played first. One whose save is always locked must not hold up the others.
        foreach (var due in backups.Due().Where(due => due.Sessions.Length > 0).OrderByDescending(due => due.GameId == latest).ThenByDescending(due => due.Sessions[^1].Ended))
        {
            stop.ThrowIfCancellationRequested();
            var last = due.Sessions[^1];
            int tries = tried.TryGetValue(due.GameId, out var before) && before.Last == last ? before.Tries : 0;
            if (tries >= MostTries) continue; // Again after the next session, or at the next start of Sofaro.
            try
            {
                if (find(due.GameId) is not { } game) continue; // Not in the library now, for example on a missing drive.
                waiting[game.Id] = true;
                var result = backups.AfterGame(game, last, stop, patient: stood.GetValueOrDefault(due.GameId) != last);
                if (result.Outcome == BackupOutcome.StillRunning) stood[due.GameId] = last;
                else stood.Remove(due.GameId);
                if (result.Outcome == BackupOutcome.Stopped) break;
                // Waiting for a restore or for the end of the game is no try.
                bool once = result.Outcome is BackupOutcome.Failed or BackupOutcome.Incomplete || result.Owes;
                if (once) tried[due.GameId] = (last, tries + 1);
                later |= result.Outcome is BackupOutcome.StillRunning or BackupOutcome.Busy ||
                    once && tries + 1 < MostTries;
                known[game.Id] = backups.Status(game);
                foreach (var id in game.Ids) waiting.TryRemove(id, out _);
                Report(game, result);
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                tried[due.GameId] = (last, tries + 1);
                later |= tries + 1 < MostTries;
                waiting.TryRemove(due.GameId, out _);
                Log?.Invoke($"Backup of {due.GameId}: {error}");
            }
        }
        if (later || backups.DueHeld) TryLater(stop);
        Mirror(stop);
        return 0;
    });

    private void Report(SaveGame game, BackupResult result)
    {
        if (result.Outcome is not (BackupOutcome.Stored or BackupOutcome.Unchanged or BackupOutcome.NoSaves))
            Log?.Invoke($"Backup of {game.Id}: {result.Outcome}. {result.Message} {string.Join(" ", result.Problems.Select(p => p.Text))}");
        if (result.LowSpace) Say(null, result.Outcome == BackupOutcome.Failed ? "The drive for backups is full. Saves are not backed up." : "The drive for backups is almost full.");
        else if (result.Outcome == BackupOutcome.Failed) Say(game.Id, $"The save of {game.Title} could not be backed up. Sofaro tries it again.");
        else if (result.Outcome is BackupOutcome.Stored or BackupOutcome.Unchanged)
        {
            if (message is { } old && (old.Game == null || game.Ids.Contains(old.Game))) message = null;
            // If it fails later, that is news again.
            lock (said) said.RemoveWhere(one => one.Game != null && game.Ids.Contains(one.Game) || one.Game == null && !result.LowSpace && one.Text != DamagedNote);
        }
        // Once for each file. A game can make and delete the same one again and again.
        foreach (var loss in result.Losses ?? [])
            if (lost.Add((game.Id, loss.Path, loss.Smaller))) message = new(game.Id, SaveTexts.Loss(game.Title, loss, backups.Clock.GetUtcNow(), backups.Clock.LocalTimeZone));
    }

    private void Say(string? game, string text)
    {
        lock (said) if (!said.Add((game, text))) return;
        message = new(game, text);
    }

    private bool MakeUp(string gameId, CancellationToken stop)
    {
        if (find(gameId) is not { } game || backups.Due().Where(due => game.Ids.Contains(due.GameId) && due.Sessions.Length > 0).MaxBy(due => due.Sessions[^1].Ended) is not { } due) return false;
        var result = backups.AfterGame(game, due.Sessions[^1], stop, patient: false);
        if (result.Outcome == BackupOutcome.Stopped) return false;
        known[game.Id] = backups.Status(game);
        Report(game, result);
        return true;
    }

    // After the restore screen, which had stopped the backups.
    public void Resume()
    {
        Fresh(screen: false);
        CatchUp(anew: true);
    }

    // For the details. Null while it is read for the first time, and for a game that never had a backup.
    public (SaveStatus? Last, bool Waiting) Status(string gameId)
    {
        if (read.TryAdd(gameId, true)) Read(gameId);
        return (known.GetValueOrDefault(gameId), waiting.ContainsKey(gameId));
    }

    private void Read(string gameId) => worker.Run(_ =>
    {
        if (find(gameId) is { } game) known.TryAdd(gameId, backups.Status(game));
        return 0;
    }).ContinueWith(done => read.TryRemove(gameId, out _), TaskContinuationOptions.NotOnRanToCompletion);

    // For the restore screen of one game. Nobody waits there for the backup of another game: that one stays due until Resume.
    public IGameSaves Of(string gameId)
    {
        Fresh(screen: true);
        worker.Interrupt();
        backups.Find ??= find;
        return new Screen(this, gameId);
    }

    private sealed class Screen(SaveCare care, string id) : IGameSaves
    {
        public Task<SavedVersions> Versions() => care.worker.Run(_ =>
        {
            if (care.find(id) is not { } game) return new SavedVersions([], null);
            var cut = care.backups.Cut(game);
            return new(care.backups.Versions(game), cut, Elsewhere: cut is { GameId: not "" } && !game.Ids.Contains(cut.GameId),
                Unreadable: care.backups.Open().Any(open => open.Id == ""));
        });

        public Task<RestorePreview> Look(BackupVersion version) => care.worker.Run(stop =>
        {
            if (care.find(id) is not { } game) return new(RestoreOutcome.PlaceUnknown, [], [], [], [], [], []);
            var plan = care.backups.Look(game, version, stop);
            // The one backup this restore has to wait for is made right here. All others are due until Resume.
            return plan is { WaitsFor: { } other, Refused: null or RestoreOutcome.OtherDue or RestoreOutcome.NeedsIncomplete } && care.MakeUp(other, stop) ? care.backups.Look(game, version, stop) : plan;
        });

        public Task<RestoreResult> Restore(BackupVersion version, RestoreChoice choice) => Alone((game, stop) => care.backups.Restore(game, version, choice, stop));
        public Task<RestoreResult> Finish(string cut) => Alone((game, stop) => care.backups.Finish(game, cut, stop));
        public Task<RestoreResult> Undo(string cut) => Alone((game, stop) => care.backups.Undo(game, cut, stop));

        public Task<bool> GiveUp(string cut) => care.worker.Run(_ =>
        {
            bool gone = care.backups.GiveUp(cut);
            if (gone && care.message?.Text == DamagedNote) care.message = null;
            if (gone) lock (care.said) care.said.Remove((null, DamagedNote));
            care.LookForCutRestores();
            return gone;
        });

        // Never beside a game, and no game starts until it is over.
        private Task<RestoreResult> Alone(Func<SaveGame, CancellationToken, RestoreResult> work)
        {
            if (!care.turn.Restore(id)) return Task.FromResult(new RestoreResult(RestoreOutcome.Running));
            return care.worker.Run(stop =>
            {
                try
                {
                    if (care.find(id) is not { } game) return new(RestoreOutcome.PlaceUnknown);
                    var result = work(game, stop);
                    care.known[game.Id] = care.backups.Status(game);
                    return result;
                }
                finally
                {
                    // First what is open now, then the lock: a game of a cut-off restore must not slip through in between.
                    try { care.LookForCutRestores(); }
                    catch
                    {
                        care.turn.Known(null); // Nobody knows, so the next start asks.
                        throw;
                    }
                    finally { care.turn.Restored(); }
                }
            }).ContinueWith(done =>
            {
                if (!done.IsCompletedSuccessfully) care.turn.Restored(); // Cancelled before it began.
                if (done.Exception is { } error) care.Log?.Invoke($"Restore of {id}: {error}");
                // After an error nobody expected some files can be swapped already. The screen then looks what is there.
                return done.IsCompletedSuccessfully ? done.Result : new RestoreResult(done.IsCanceled ? RestoreOutcome.Stopped : RestoreOutcome.Interrupted);
            }, TaskScheduler.Default);
        }
    }

    // Until everything that was asked before is done. For tests and for the end of the program.
    internal bool Idle(TimeSpan atMost)
    {
        try { return worker.Run(_ => true).Wait(atMost); }
        catch (AggregateException) { return false; }
    }

    // What is cut off here stays due.
    public void Dispose()
    {
        lock (timing)
        {
            closed = true;
            again?.Dispose();
        }
        worker.Dispose();
    }
}

// Tells of the end of a game before its session is closed. If Sofaro ends in between, the session is still open,
// and the next Sofaro comes through here again.
public sealed class SavingJournal(ISessionJournal inner, Action<string, PlayedSession> ended) : ISessionJournal
{
    private Guid told;

    public bool Locked => inner.Locked;
    public OpenSession? Load() => inner.Load();
    public void Save(OpenSession session) => inner.Save(session);
    public void Clear() => inner.Clear();
    public void LogOnce(OpenSession session, string name, DateTimeOffset at, string? cause = null, double? returnMs = null) => inner.LogOnce(session, name, at, cause, returnMs);

    public bool Complete(OpenSession session, DateTimeOffset usable, double returnMs, string? cause)
    {
        if (told != session.Run && session.End is { } end)
        {
            var from = session.Started ?? session.Requested;
            // Nobody saw the end. What changed after the last look can be the save of another game, so that time proves nothing.
            // It is noted once a minute, so a little less than two minutes later Sofaro was still there.
            var until = end.Estimated && !(end.At - session.Seen < TimeSpan.FromMinutes(2)) ? session.Seen ?? session.SeenBeforeSleep ?? from : end.At;
            ended(session.GameId, new(from, until < from ? from : until));
            told = session.Run;
        }
        return inner.Complete(session, usable, returnMs, cause);
    }
}
