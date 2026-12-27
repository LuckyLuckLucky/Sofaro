namespace Sofaro.Core;

public enum PowerAction { Sleep, Restart, ShutDown }

public interface IPower
{
    // Null: accepted. Otherwise what the player is told. Can block, for sleep until the PC is awake again.
    string? Request(PowerAction action);
}

// Only writes down what was asked for. For every automatic run, so that none can turn the PC off.
public sealed class PowerLog(Action<string> write) : IPower
{
    public string? Request(PowerAction action)
    {
        write(action.ToString());
        return null;
    }
}

// Keeps the request away from the drawing thread, one at a time.
public sealed class PowerJob(IPower power, Func<Func<string?>, Task<string?>>? run = null)
{
    private readonly Func<Func<string?>, Task<string?>> run = run ?? Task.Run;
    private Task<string?>? work;

    // False: the last request has no answer yet.
    public bool Start(PowerAction action)
    {
        if (work != null) return false;
        work = run(() => power.Request(action));
        return true;
    }

    // Once per frame. True once per request.
    public bool Finished(out string? problem)
    {
        problem = null;
        if (work is not { IsCompleted: true } done) return false;
        work = null;
        problem = done.IsCompletedSuccessfully ? done.Result : done.Exception?.InnerException?.Message ?? "The request was cancelled.";
        return true;
    }
}
