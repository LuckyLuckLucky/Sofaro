namespace Sofaro.Core;

// The memory Sofaro holds in RAM. Gives it back to Windows, or takes the usual rank again. It never throws.
public interface IOwnMemory
{
    void Release();
    void Usual();
}

// While a game runs and Sofaro draws nothing, its memory belongs to the game. Not at once: a game that ends in the first
// seconds, or a short look back, would only pay for it.
public sealed class GameRest(IOwnMemory memory)
{
    public const int AfterMs = 5000;
    private long? still;
    private bool released;

    // Every tick, before anything is drawn again.
    public void Tick(bool drawing, long now)
    {
        if (drawing)
        {
            still = null;
            if (!released) return;
            released = false;
            memory.Usual();
        }
        else if (!released && now - (still ??= now) >= AfterMs)
        {
            released = true;
            memory.Release();
        }
    }
}
