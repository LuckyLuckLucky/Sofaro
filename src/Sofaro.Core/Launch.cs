namespace Sofaro.Core;

// The executable can be a starter. Folder, process name and exclusions describe the actual game.
// RealFolder is the install folder behind junctions and the like. Resolve fills it in.
public sealed record Game(string Id, string Executable, string[] Arguments, string InstallFolder,
    string? ProcessName = null, bool ViaLauncher = false, string[]? Exclude = null,
    string? RealFolder = null, string? Title = null, string? Console = null, string? Genre = null)
{
    // Its drive was not there at the last search. It starts only when its files answer again.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Offline { get; init; }

    // The console a port was made from. Console is then "Recompilation", because it stands with the ports and not with the games for that console.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Original { get; init; }

    // A program of the player that can be open already, like Discord. Then it is shown and followed, instead of refusing a second start.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Joins { get; init; }

    // Only for the start itself, added to those of Sofaro.
    [System.Text.Json.Serialization.JsonIgnore]
    public (string Name, string Value)[]? Variables { get; init; }
}
// Shelf, Details and Query say where a game was started. Only open.json uses them, selection.json never decides the screen.
public sealed record Selection(string World, string Console, string List, string Game, double Scroll,
    bool Shelf = false, bool Details = false, string? Query = null);
public sealed record ProcessKey(int Pid, DateTimeOffset Created);
public sealed record GameEnd(DateTimeOffset At, int? ExitCode, bool Estimated = false);
public sealed record StartFailure(DateTimeOffset At, string Event, string Cause);
// One question "keep waiting or stop?". Kept is empty while it is open.
public sealed record SlowStart(DateTimeOffset Asked, DateTimeOffset? Kept = null);
public sealed record GameReturn(DateTimeOffset Usable, double ReturnMs, string? Cause);
public sealed record Observation(ProcessKey[] Live, GameEnd? End = null, ProcessKey? FirstSeen = null);

public interface IGameTracker
{
    // The install folder in the form that is saved and compared, now and after a restart. Never throws for a bad path.
    Game Resolve(Game game);
    // Null means the game already runs. Start errors are reported as IOExceptions.
    ProcessKey? Start(Game game);
    // The saved processes that still run. If none does: new matches created since the game (or the request) started.
    ProcessKey[] Recover(OpenSession saved);
    // Fresh forces a complete search, regardless of the schedule.
    Observation Poll(bool fresh = false);
    void Detach();
}

// Seen is when the game was last seen running, about once a minute. AwayMs is the time the PC slept meanwhile.
// SeenBeforeSleep is the last look before the PC slept. Only that proves how long the game ran when it ended in its sleep.
public sealed record OpenSession(Guid Run, string GameId, Selection Selection, DateTimeOffset Requested,
    string InstallFolder, string? ProcessName, ProcessKey[] Processes, DateTimeOffset? Started = null,
    GameEnd? End = null, bool ViaLauncher = false, string[]? Exclude = null, string? RealFolder = null,
    StartFailure? Failure = null, GameReturn? Returned = null, DateTimeOffset? MatchedAt = null,
    DateTimeOffset? RecoveredAt = null, DateTimeOffset? WaitingAt = null, SlowStart[]? Slow = null,
    DateTimeOffset? Seen = null, double AwayMs = 0, DateTimeOffset? SeenBeforeSleep = null)
{
    // Who plays. Null is the first profile, and every session from before there were any.
    public string? Profile { get; init; }
}

public interface ISessionJournal
{
    // Another session may be waiting behind a lock or a newer run. Try again while browsing.
    bool Locked { get; }
    OpenSession? Load();
    void Save(OpenSession session);
    void Clear();
    // Skips an event this run already has on that day. At must be a saved time, so a repeat finds the same file.
    // Throws an IO error only if all alternate logs fail. The controller retains the open session for retry.
    void LogOnce(OpenSession session, string name, DateTimeOffset at, string? cause = null, double? returnMs = null);
    // False: the session could not be recorded anywhere. Keep it open and try again.
    bool Complete(OpenSession session, DateTimeOffset usable, double returnMs, string? cause);
}

public enum LaunchState { Browsing, Launching, StartSlow, Running, Returning, StartFailed, AlreadyRunning, Recovered, ReturnWaiting }
public enum InputMode { Enabled, Ignored, WaitForRelease }
public enum FocusRequest { None, Activate, Attention }
