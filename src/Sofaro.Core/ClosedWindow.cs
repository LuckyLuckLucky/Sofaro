namespace Sofaro.Core;

// Some games close their window and stay behind as a process (Slay the Spire, 2026-12-24). To the player such a game is over, and to Sofaro it
// still runs. Looked at only while the menu over the game is open, so it costs nothing during play.
public sealed class ClosedWindow
{
    // A game that changes to fullscreen or loads its next part can be without a window for a moment.
    public const int LongMs = 5_000, EveryMs = 500;

    private long? since;
    private long next;

    public bool Closed { get; private set; }

    // Gone: the game had a window, and none of its programs has one now. Asked twice a second at most. True once, when it is certain.
    public bool Tick(long now, bool looks, Func<bool> gone)
    {
        if (!looks)
        {
            (since, Closed, next) = (null, false, 0);
            return false;
        }
        if (now < next) return false;
        next = now + EveryMs;
        if (!gone())
        {
            (since, Closed) = (null, false);
            return false;
        }
        since ??= now;
        if (Closed || now - since < LongMs) return false;
        return Closed = true;
    }
}
