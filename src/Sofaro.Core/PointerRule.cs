namespace Sofaro.Core;

/// <summary>Whether the pointer of the mouse is hidden over Sofaro. Only a mouse that is really moved brings it back: a table that shakes
/// moves it by one point.</summary>
public sealed class PointerRule
{
    public const int RestMs = 2_000;
    private const int PauseMs = 500; // After that a new movement begins.
    private const float Least = 6;

    private long? moved, began;
    private float way;

    public bool Hidden { get; private set; }

    public void Mouse(float distance, long now)
    {
        if (now - began > PauseMs) way = 0;
        began = now;
        way += distance;
        if (way < Least) return;
        (moved, Hidden) = (now, false);
    }

    // A button, a stick that is pushed, or a key.
    public void Press() => (Hidden, way) = (true, 0);

    // Front: Sofaro is the window in front and no game runs. Otherwise the pointer belongs to somebody else.
    public void Tick(bool front, long now)
    {
        if (!front) (Hidden, moved) = (false, now);
        else if (now - (moved ??= now) >= RestMs) Hidden = true;
    }
}
