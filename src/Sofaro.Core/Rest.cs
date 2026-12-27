namespace Sofaro.Core;

// What the player rests on. Going quickly through a list asks for nothing on the way: the last one stays until the next one has been chosen for a moment.
public sealed class Rest<T>(int waitMs) where T : class
{
    private T? shown, wanted;
    private long since;

    public T Of(T now, long at)
    {
        if (!Equals(now, wanted)) (wanted, since) = (now, at);
        if (shown == null || at - since >= waitMs) shown = wanted;
        return shown!;
    }

    // The next one is shown at once.
    public void Clear() => (shown, wanted) = (null, null);
}
