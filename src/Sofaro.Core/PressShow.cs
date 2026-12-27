namespace Sofaro.Core;

/// <summary>How deep the selected button is pressed, 0 to 1. It goes down with the thumb and comes back when that lets go, so the player sees that the
/// press has arrived, also when the answer to it takes a moment.</summary>
public sealed class PressShow
{
    private const double Down = .06, Up = .16; // Seconds for the whole way.
    private bool pressed;

    public double Depth { get; private set; }

    // Began: a press that counts here has just come. A button that is still held from the page before is none.
    public double Tick(double delta, bool began, bool held)
    {
        delta = Math.Clamp(delta, 0, .05); // A long picture must not skip it.
        pressed |= began;
        if (pressed) Depth = Math.Min(1, Depth + delta / Down);
        else Depth = Math.Max(0, Depth - delta / Up);
        // The shortest tap still goes all the way down.
        if (Depth == 1 && !held) pressed = false;
        return Depth;
    }

    // Another page: its button was not pressed.
    public void Reset() => (pressed, Depth) = (false, 0);
}
