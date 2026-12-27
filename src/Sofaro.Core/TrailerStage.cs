namespace Sofaro.Core;

// Where a trailer comes from. A file and one that is kept are there at once, everything else has to be loaded first.
// Clip: a file that Lumen made out of pictures.
public enum TrailerKind { File, Kept, Steam, YouTube, Pictures, Clip }

// Opening: the details stay until the first picture is there. Starts: the stage is open and nothing was seen on it yet. Only
// YouTube needs that, because its player has to be visible before it may begin.
public enum TrailerState { Closed, Opening, Starts, Plays, Paused }

// What the shell has to do. Start always closes what was open before.
public enum TrailerOrder { None, Start, Pause, GoOn, Close, Earlier, Later, Sound }

/// <summary>The trailer from the button to the way back, without any video. Times are milliseconds of one steady clock.</summary>
public sealed class TrailerStage
{
    public const int LoadingMs = 300, KeptMs = 2_000, FileMs = 15_000, OtherMs = 8_000, ProblemMs = 4_000;
    public const string CannotPlay = "The trailer cannot be played right now.", CannotLoad = "The pictures cannot be loaded right now.", NoPictures = "There are no pictures of this game.";

    private TrailerKind[] sources = [];
    private long opened, failed = long.MinValue;
    private string? why;
    private bool seen, wanted; // Wanted: the sound, as the player chose it.

    public TrailerState State { get; private set; }

    // Which source is being tried or plays. Every answer names the one it belongs to: a late one of another source is nothing.
    public int Source { get; private set; }
    public TrailerKind Kind => sources[Source];
    public bool Sound { get; private set; } = true;
    public bool OnStage => State is TrailerState.Starts or TrailerState.Plays or TrailerState.Paused;

    public TrailerStage(bool sound = true) => Sound = wanted = sound;

    public bool Loading(long now) => State == TrailerState.Opening && now - opened >= LoadingMs;
    public string? Problem(long now) => State == TrailerState.Closed && failed != long.MinValue && now - failed < ProblemMs ? why ?? (sources.All(kind => kind is TrailerKind.Pictures or TrailerKind.Clip) ? CannotLoad : CannotPlay) : null;

    // The sound was not allowed. The choice of the player stays, only this trailer is silent until somebody asks for sound.
    public void Muted() => Sound = false;

    // Another game is shown. The message belongs to the one before.
    public void Forget() => failed = long.MinValue;

    public TrailerOrder Open(long now, TrailerKind[] from)
    {
        if (State != TrailerState.Closed || from.Length == 0) return TrailerOrder.None;
        (sources, Source, opened, failed, State, seen) = (from, 0, now, long.MinValue, TrailerState.Opening, false);
        Sound = wanted;
        return TrailerOrder.Start;
    }

    // The first picture of this source is there.
    public void Shown(int source)
    {
        if (State is not (TrailerState.Opening or TrailerState.Starts or TrailerState.Paused) || source != Source) return;
        seen = true;
        // Paused before anything was seen: it stays so.
        if (State != TrailerState.Paused) State = TrailerState.Plays;
    }

    // The player is ready and has to be seen now. It gets its time once more, and again as long as something happens in it.
    public void Ready(int source, long now)
    {
        if (State is not (TrailerState.Opening or TrailerState.Starts) || source != Source) return;
        (State, opened) = (TrailerState.Starts, now);
    }

    // It cannot be opened, or it broke in the middle. In the middle nobody wants the beginning of another one.
    // Reason: what the player reads when nothing else can be tried.
    public TrailerOrder Broken(int source, long now, string? reason = null)
    {
        if (State == TrailerState.Closed || source != Source) return TrailerOrder.None;
        if (seen) return Close();
        if (Source + 1 < sources.Length)
        {
            Source++;
            (opened, State) = (now, TrailerState.Opening);
            return TrailerOrder.Start;
        }
        (failed, why) = (now, reason);
        return Close();
    }

    public TrailerOrder Ended(int source) => OnStage && source == Source ? Close() : TrailerOrder.None;

    // A file lies where the player put it, and that disk can be asleep. A broken or missing one says so at once. A kept trailer
    // lies in the profile, on a disk that is awake.
    private int Patience => Kind switch { TrailerKind.File or TrailerKind.Clip => FileMs, TrailerKind.Kept => KeptMs, _ => OtherMs };

    // Once per frame.
    public TrailerOrder Tick(long now)
    {
        if (opened == long.MaxValue) opened = now;
        return State is TrailerState.Opening or TrailerState.Starts && now - opened >= Patience ? Broken(Source, now) : TrailerOrder.None;
    }

    // Another window, sleep or a lost controller. It goes on only when the player says so.
    public TrailerOrder Interrupt()
    {
        if (State is not (TrailerState.Plays or TrailerState.Starts)) return TrailerOrder.None;
        State = TrailerState.Paused;
        return TrailerOrder.Pause;
    }

    // Something else let it go on, like a click with the mouse into YouTube's player.
    public void Resume()
    {
        if (State == TrailerState.Paused && seen) State = TrailerState.Plays;
    }

    // Also before a game starts and when the game is gone.
    public TrailerOrder Close()
    {
        if (State == TrailerState.Closed) return TrailerOrder.None;
        State = TrailerState.Closed;
        return TrailerOrder.Close;
    }

    public TrailerOrder Press(Commands command)
    {
        if (State == TrailerState.Closed) return TrailerOrder.None;
        if (command.Back) return Close();
        // A second press while it opens must not pause a video nobody has seen yet.
        if (!OnStage || State == TrailerState.Starts) return TrailerOrder.None;
        if (command.Change != 0) return command.Change < 0 ? TrailerOrder.Earlier : TrailerOrder.Later;
        if (command.Options && Kind is (TrailerKind.Pictures or TrailerKind.Clip)) return TrailerOrder.None; // They have no sound.
        if (command.Options)
        {
            Sound = wanted = !Sound;
            return TrailerOrder.Sound;
        }
        if (!command.Accept) return TrailerOrder.None;
        // It waits again for its first picture, with all of its time.
        if (!seen) (State, opened) = (TrailerState.Starts, long.MaxValue);
        else State = State == TrailerState.Plays ? TrailerState.Paused : TrailerState.Plays;
        return State == TrailerState.Paused ? TrailerOrder.Pause : TrailerOrder.GoOn;
    }
}
