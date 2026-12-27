namespace Sofaro.Core;

/// <summary>Tells a click with the mouse into YouTube's player from the answer to our own command. The page says only "paused" or
/// "plays", and it says it late. So a state counts as a click when it has stood for a while and nothing was sent before it.
/// Times are milliseconds of one steady clock.</summary>
public sealed class ClickWatch
{
    public const int Stands = 400, Quiet = 600;
    private long since = long.MinValue, sent = long.MinValue;
    private bool stopped;

    // Play, pause or a jump. YouTube pauses for a moment while it jumps.
    public void Sent(long now) => sent = now;

    // Once per frame. True when somebody else changed it, so that Sofaro has to follow the page.
    public bool Clicked(bool pageStopped, bool plays, long now)
    {
        if (since == long.MinValue || pageStopped != stopped) (stopped, since) = (pageStopped, now);
        return stopped == plays && now - since >= Stands && (sent == long.MinValue || now - sent >= Quiet);
    }
}
