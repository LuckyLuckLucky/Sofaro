namespace Sofaro.Core;

// Holds the programs of a game still. Whatever happens to Sofaro, they go on by themselves: when it ends, and when it hangs.
public interface IProcessHold : IDisposable
{
    // Windows 11 and newer.
    bool Works { get; }
    // All of them or none. Those that are held already stay held.
    bool Hold(ProcessKey[] programs);
    // Once per frame. False: it was too long since the last one, so they go on already.
    bool Renew();
    void Release();
}

/// <summary>The game stands still while the menu lies over it, when the player wants that. As soon as anything needs the game it goes on, and then it
/// is not held again before the menu is opened the next time.</summary>
public sealed class GamePause(IProcessHold hold) : IDisposable
{
    // The game first has to notice that it is behind: many go out of fullscreen, turn their sound down or save something then.
    public const int AfterMs = 800;

    private long? since;
    private bool goes;
    private ProcessKey[] seen = [];

    // The name of the option of one game. Without a value it is as in the settings.
    public const string Option = "pause";
    public static bool? Read(string? value) => value switch { "on" => true, "off" => false, _ => null };

    public bool Works => hold.Works;
    public bool Held { get; private set; }
    public bool Refused { get; private set; } // It belongs to somebody with more rights.

    // Once per frame. Asked: the player has opened the menu, and nothing else has come to the front since. Live: what runs now. Programs: which of
    // these belong to the game, and none of them while it must not be held. Slow, so only looked up when it is needed.
    public void Tick(long now, bool asked, ProcessKey[] live, Func<ProcessKey[]> programs)
    {
        if (!asked)
        {
            Release();
            (goes, Refused) = (false, false);
            return;
        }
        if (Held && !hold.Renew()) LetGo();
        if (goes) return;
        since ??= now;
        // It can start another program while only some of them are held.
        if (now - since < AfterMs || Held && live.SequenceEqual(seen)) return;
        if (programs() is not { Length: > 0 } own)
        {
            // Not yet, for example because its window is not there. Looked at again after the same time.
            Release();
            since = now;
            return;
        }
        (Held, seen) = (hold.Hold(own), live);
        // It belongs to somebody with more rights. Asking again in every frame changes nothing.
        goes = Refused = !Held;
    }

    // Before anything that the game has to do itself: come to the front, close, write its save, or let Windows shut down.
    public void LetGo()
    {
        Release();
        goes = true;
    }

    private void Release()
    {
        since = null;
        if (Held) hold.Release();
        (Held, seen) = (false, []);
    }

    public void Dispose()
    {
        Release();
        hold.Dispose();
    }
}
