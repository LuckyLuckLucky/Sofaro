using System.Diagnostics;
using System.Runtime.InteropServices;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// Renews: the pictures come from OpenGL, see DisplayRenew.
public sealed class WindowDisplay(nint window, Action<string> log, bool probe, Action<string>? trace = null, bool renews = false)
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public PixelRect Bounds, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    // Public DEVMODEW layout. Leave the printer union and unused fields zeroed.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    internal struct Mode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(84)] public int Orientation;
        [FieldOffset(88)] public int FixedOutput;
        [FieldOffset(168)] public int Bits;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(180)] public int Flags;
        [FieldOffset(184)] public int Hz;
    }

    private delegate bool Callback(nint monitor, nint dc, nint rect, nint data);
    [DllImport("user32")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, Callback callback, nint data);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, int flags);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out PixelRect rect);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int how);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool EnumDisplaySettingsW(string? device, int index, ref Mode mode);

    internal static Mode? ReadMode(string? device, int index)
    {
        var mode = new Mode { Size = 220 };
        return EnumDisplaySettingsW(device, index, ref mode) ? mode : null;
    }

    private static MonitorInfo? Info(nint handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(handle, ref info) ? info : null;
    }

    internal static DisplayArea[] Screens()
    {
        var screens = new List<DisplayArea>();
        return EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            if (Info(handle) is not { } info) return false;
            screens.Add(new(info.Device, info.Bounds, ReadMode(info.Device, -1)?.Hz ?? 0, (info.Flags & 1) != 0));
            return true;
        }, 0) ? screens.ToArray() : [];
    }

    internal static PixelRect? Bounds(nint handle) =>
        !IsIconic(handle) && GetWindowRect(handle, out var rect) ? rect : null;

    private readonly DisplayFit fit = new(Info(MonitorFromWindow(window, 2))?.Device ?? "");
    private readonly DisplayRenew renewal = new(Info(MonitorFromWindow(window, 2))?.Bounds);
    private DisplayArea[] previous = [], seen = [];
    private long next, quick;
    private LaunchState? last;
    private bool measure = probe;

    // Menu: our menu lies over a running game.
    public void Poll(LaunchState state, bool menu = false)
    {
        var now = Environment.TickCount64;
        if (now < next && last == state) return;
        // After a change of the screens the next looks come quickly, so the player sees half a picture as short as possible.
        next = now + (now < quick ? 100 : 500);
        last = state;
        var start = measure ? Stopwatch.GetTimestamp() : 0;
        Fit(state, menu);
        if (measure)
        {
            measure = false;
            log($"display poll: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F3} ms");
        }
    }

    private void Fit(LaunchState state, bool menu)
    {
        var screens = Screens();
        var bounds = Bounds(window);
        var target = fit.Update(screens, state, bounds, log, menu);
        long now = Environment.TickCount64;
        if (!seen.SequenceEqual(screens)) (seen, quick) = (screens, now + 3000);
        if (trace != null)
        {
            if (!previous.SequenceEqual(screens))
                trace($"monitors [{string.Join(", ", screens.AsEnumerable())}]");
            previous = screens;
            var covered = bounds is { } rect && fit.Target(screens)?.Bounds.CoveredBy(rect) == true;
            var result = bounds == null ? "no window" : target == null ? "skip" : "re-fit";
            trace($"Poll state={state} window={bounds} covered={covered} result={result}");
        }
        // Only in front: behind another program, perhaps a game that Sofaro knows nothing of, it waits until the player comes back.
        if (renews && fit.Target(screens) is { } screen && renewal.Due(screen.Bounds, target == null && bounds is { } lies && lies != screen.Bounds && screen.Bounds.CoveredBy(lies) &&
            (menu || state is LaunchState.Browsing or LaunchState.StartFailed or LaunchState.AlreadyRunning) && WindowFocus.InFront(window), now))
        {
            // Both in one go, so nobody sees the desktop.
            const int minimizeWithoutActivating = 7, restore = 9;
            ShowWindow(window, minimizeWithoutActivating);
            ShowWindow(window, restore);
            bool front = WindowFocus.InFront(window);
            if (!front) log($"In front again after the change of the screen: {WindowFocus.BringToFront(window)}");
            trace?.Invoke($"Renewed after={Bounds(window)} front={front}");
            return;
        }
        if (target == null || bounds == null) return;
        var b = target.Bounds;
        var below = screens.LastOrDefault(s => s != target && Math.Abs(s.Bounds.Top - b.Bottom) <= 5 &&
            s.Bounds.Left <= b.Right && b.Left <= s.Bounds.Right);
        var right = screens.LastOrDefault(s => s != target && Math.Abs(s.Bounds.Left - b.Right) <= 5 &&
            s.Bounds.Top <= b.Bottom && b.Top <= s.Bounds.Bottom);
        var expandRight = below != null && (right == null || below.Hz <= right.Hz);
        const uint noActivate = 0x10, noZOrder = 0x04;
        trace?.Invoke($"SetWindowPos state={state} before={bounds} target={target}");
        var success = SetWindowPos(window, 0, b.Left, b.Top, b.Right - b.Left + (expandRight ? 2 : 0),
            b.Bottom - b.Top + (expandRight ? 0 : 2), noActivate | noZOrder);
        trace?.Invoke($"SetWindowPos state={state} returned={success} after={Bounds(window)}");
    }
}
