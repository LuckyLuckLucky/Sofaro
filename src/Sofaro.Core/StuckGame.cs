namespace Sofaro.Core;

/// <summary>A game that was held under the menu came to the front again and answers nothing any more: a black picture over everything, and nobody would say what to do. Sofaro then
/// comes back once and leads to its end. Only right after the menu, because a game may well answer nothing for a while when it loads.</summary>
public sealed class StuckGame
{
    // Windows itself calls a window hung after five seconds without an answer, so these come on top.
    public const int WatchMs = 20_000, EveryMs = 500, LongMs = 1_500;
    private long? until, since;
    private long looked;
    private bool held;

    // The menu lies over it, and it stands still.
    public void Held() => held = true;

    // It has the front again.
    public void Back(long now)
    {
        (until, since, looked) = (held ? now + WatchMs : null, null, now);
        held = false;
    }

    public void Stop() => (until, since, held) = (null, null, false);

    // Once per frame while the game is in front. Hung: what Windows says about its window. True: it is stuck, said once.
    public bool Tick(long now, Func<bool> hung)
    {
        if (until is not { } end || now - looked < EveryMs) return false;
        looked = now;
        if (!hung())
        {
            since = null;
            if (now >= end) until = null;
            return false;
        }
        since ??= now;
        if (now - since < LongMs) return false;
        Stop();
        return true;
    }
}
