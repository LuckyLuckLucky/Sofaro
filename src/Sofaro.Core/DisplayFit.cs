namespace Sofaro.Core;

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public bool CoveredBy(PixelRect window) =>
        window.Left == Left && window.Top == Top &&
        window.Right - Right is >= 0 and <= 2 && window.Bottom - Bottom is >= 0 and <= 2 &&
        (window.Right == Right || window.Bottom == Bottom);
}

// Hz: of the picture. The window hangs over the screen by two points on one side, or Windows and the driver take it for real fullscreen.
public sealed record DisplayArea(string Device, PixelRect Bounds, int Hz, bool Primary);

public sealed class DisplayFit(string device)
{
    private DisplayArea[] previous = [];
    private bool pending;
    private int attempts;
    private bool stopped;

    public DisplayArea? Target(DisplayArea[] screens) =>
        screens.FirstOrDefault(s => s.Device == device) ?? screens.FirstOrDefault(s => s.Primary);

    public DisplayArea? Update(DisplayArea[] screens, LaunchState state, PixelRect? window = null,
        Action<string>? log = null, bool menu = false)
    {
        var sorted = screens.OrderBy(s => s.Device, StringComparer.Ordinal).ToArray();
        if (!previous.SequenceEqual(sorted))
        {
            pending = true;
            attempts = 0;
            stopped = false;
        }
        if (stopped) return null;
        previous = sorted;
        var target = Target(screens);
        if (target == null) return null;
        if (window is { } rect)
        {
            // Exactly the size of the screen: Windows has taken the two points away while it changed the resolution.
            if (target.Bounds.CoveredBy(rect) && rect != target.Bounds) attempts = 0;
            else pending = true;
        }
        // A game can change the size of the screen, and then our menu has to fill it too. Behind a game our window is nobody's business.
        if (!pending || !(menu && state is LaunchState.Running or LaunchState.Recovered) && state is not (LaunchState.Browsing or LaunchState.Returning or LaunchState.ReturnWaiting
            or LaunchState.StartFailed or LaunchState.AlreadyRunning)) return null;

        if (attempts >= 3)
        {
            stopped = true;
            log?.Invoke($"display re-fit gave up: window {window}, monitor {target.Bounds}");
            return null;
        }
        if (window.HasValue) attempts++;
        device = target.Device;
        pending = false;
        return target;
    }
}
