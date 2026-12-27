namespace Sofaro.Core;

// Decides when the window has to be put away and brought back once, so its picture gets a surface of the new size. The OpenGL driver of
// Intel never makes that surface larger than the screen was when the window came up: after 1920 × 1080 → 2560 × 1440 only a part of
// the screen was painted. Nothing else helped: another size, a hidden window, a cleared picture, a new context (task 083).
// First: the screen as it was when the window came up. A television can change while Sofaro still starts.
public sealed class DisplayRenew(PixelRect? first = null)
{
    private (int Width, int Height)? known = first is { } at ? (at.Right - at.Left, at.Bottom - at.Top) : null;
    private long? since;

    // Windows and the driver need a moment after the change.
    public const int Settles = 400;

    // One call per look at the screens. Fits: the window covers this screen and hangs over it a little, and no game has it. A window of
    // exactly the size of the screen is real fullscreen for the driver, and then putting it away changes nothing. Now in milliseconds.
    public bool Due(PixelRect screen, bool fits, long now)
    {
        var (width, height) = (screen.Right - screen.Left, screen.Bottom - screen.Top);
        known ??= (width, height);
        if (width <= known.Value.Width && height <= known.Value.Height || !fits)
        {
            since = null;
            return false;
        }
        if (now - (since ??= now) < Settles) return false;
        known = (Math.Max(width, known.Value.Width), Math.Max(height, known.Value.Height));
        since = null;
        return true;
    }
}
