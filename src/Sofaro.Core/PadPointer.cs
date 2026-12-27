namespace Sofaro.Core;

// What the controller holds right now. Sticks from -1 to 1, right and down are positive.
public readonly record struct PadHeld(double LeftX = 0, double LeftY = 0, double RightX = 0, double RightY = 0, bool A = false, bool B = false, bool X = false, bool Y = false);

// What the mouse does now. X, Y in points of the screen, Wheel in the units of Windows (120 is one notch, up is positive).
// Left and Right are set only when a button changes. Back: one page back. Close: the player wants to leave the program.
public readonly record struct PointerStep(int X = 0, int Y = 0, int Wheel = 0, bool? Left = null, bool? Right = null, bool Back = false, bool Close = false, bool Keys = false)
{
    public bool IsNothing => this == default;
}

/// <summary>A controller as a mouse, for web pages: the left stick moves the pointer, the right one scrolls, A clicks, X is the right button, Y the keyboard on the screen. B is one page
/// back when it is let go, and leaves the program when it is held.</summary>
/// <remarks>The speed counts in heights of the screen, so it feels the same at 1080 and at 2160 lines and at every frame rate. What was held before it
/// began means nothing until it is let go.</remarks>
public sealed class PadPointer
{
    public const int CloseMs = 1_000;
    private const double Dead = .18, Longest = .1; // Seconds: after a pause the pointer must not jump.
    private const double Speed = .75, Fast = 1.6, FastAfter = .35; // Heights a second, and how much more after so long at the edge.
    private const double Notches = 11; // A second, with the stick at its edge.
    private double x, y, wheel, edge, held;
    private bool a, b, keys, right, ready, closed;

    public PointerStep Tick(PadHeld now, double seconds, int height)
    {
        seconds = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, Longest) : 0;
        if (!ready)
        {
            // The press that opened the page is still down.
            ready = !now.A && !now.B && !now.X && !now.Y;
            now = now with { A = false, B = false, X = false, Y = false };
        }
        var (moveX, moveY, push) = Push(now.LeftX, now.LeftY);
        edge = push >= .98 ? edge + seconds : 0;
        double speed = Speed * height * Math.Pow(push, 2) * (1 + (Fast - 1) * Math.Clamp((edge - FastAfter) / .5, 0, 1)) * seconds;
        x += moveX * speed;
        y += moveY * speed;
        var (_, roll, turned) = Push(0, now.RightY);
        wheel -= roll * Math.Pow(turned, 1.5) * Notches * 120 * seconds;
        var step = new PointerStep(Whole(ref x), Whole(ref y), Whole(ref wheel), now.A != a ? now.A : null, now.X != right ? now.X : null, Keys: now.Y && !keys);
        (a, right, keys) = (now.A, now.X, now.Y);
        if (now.B) held = b ? held + seconds * 1000 : 0;
        // Held long enough is the way out and not one page back as well.
        if (now.B && !closed && held >= CloseMs) (closed, step) = (true, step with { Close = true });
        if (!now.B && b) (step, closed) = (step with { Back = !closed }, false);
        b = now.B;
        return step;
    }

    // The controller is gone, or another window is in front. Nothing may stay pressed, and what is held now begins anew.
    public PointerStep Release()
    {
        var step = new PointerStep(Left: a ? false : null, Right: right ? false : null);
        (a, b, keys, right, ready, closed) = (false, false, false, false, false, false);
        (x, y, wheel, edge, held) = (0, 0, 0, 0, 0);
        return step;
    }

    // The direction, and how far the stick is pushed outside of its dead zone, 0 to 1. A worn stick never rests exactly in the middle.
    private static (double X, double Y, double Push) Push(double x, double y)
    {
        double far = Math.Sqrt(x * x + y * y);
        if (!double.IsFinite(far) || far <= Dead) return default;
        return (x / far, y / far, Math.Min(1, (far - Dead) / (1 - Dead)));
    }

    // Parts of a point are kept, or a stick that is pushed a little would never move anything.
    private static int Whole(ref double sum)
    {
        int whole = (int)sum;
        sum -= whole;
        return whole;
    }
}
