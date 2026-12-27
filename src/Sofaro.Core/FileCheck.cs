namespace Sofaro.Core;

// Why a game cannot start, in plain words. MayRun: Sofaro can be wrong about it, so the player may start it anyway.
public sealed record StartProblem(string Text, bool MayRun = false)
{
    public static readonly StartProblem NotFound = new("The game was not found");
}

// Asks whether a game is still on disk. The disk can sleep or a network drive can hang, so the
// question runs on a worker, only one at a time, and an open question never holds up the screen.
public sealed class FileCheck(TimeProvider time, Func<Game, StartProblem?> look)
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(150);
    private Task<StartProblem?>? worker;
    private Game? asked;
    private bool open, again;
    private long since;

    // The last answer for the game asked about. Without an answer the game counts as present.
    public StartProblem? Problem { get; private set; }

    // The same, but only when it is about this game. Nothing is asked for it.
    public StartProblem? Known(Game game) => asked?.Id == game.Id && !open ? Problem : null;

    // The question is still open. Problem is then what the last answer said, which can be out of date.
    public bool Pending => open;

    // A start waits this long for the answer, then it goes ahead.
    public bool Waiting => open && time.GetElapsedTime(since) < Limit;

    public static StartProblem? OnDisk(Game game) =>
        Directory.Exists(game.InstallFolder) && File.Exists(game.Executable) ? null : StartProblem.NotFound;

    public void Ask(Game game)
    {
        if (asked?.Id != game.Id) Problem = null;
        asked = game;
        since = time.GetTimestamp();
        open = true;
        again = worker != null;
        if (!again) Start();
    }

    // Once per frame.
    public void Poll()
    {
        if (worker is not { IsCompleted: true } done) return;
        worker = null;
        if (again)
        {
            again = false;
            Start();
            return;
        }
        open = false;
        // Reading the exception marks it as seen. A check that failed says nothing about the game.
        Problem = done.Exception == null ? done.Result : null;
    }

    private void Start()
    {
        var game = asked!;
        worker = Task.Run(() => look(game));
    }
}
