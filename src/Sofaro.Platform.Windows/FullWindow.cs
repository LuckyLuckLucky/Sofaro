using System.Runtime.InteropServices;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>How large the window of the running game is, and making it as large as its screen. For FullFrame.</summary>
public static class FullWindow
{
    // Window: null for one with a frame, a title or that is not there any more.
    public static (FrameBox? Window, FrameBox Screen) Look(nint window)
    {
        var info = new Info { Size = Marshal.SizeOf<Info>() };
        if (window == 0 || !GetMonitorInfoW(MonitorFromWindow(window, 2), ref info)) return default;
        const long caption = 0x00C00000, sizes = 0x00040000;
        bool plain = ((long)GetWindowLongPtrW(window, -16) & (caption | sizes)) == 0;
        return (plain && GetWindowRect(window, out var box) ? box : null, info.Screen);
    }

    // Whether this screen can be larger than it is now. Asked once for each game.
    public static bool CanGrow(nint window)
    {
        var info = new Named { Size = Marshal.SizeOf<Named>() };
        if (window == 0 || !GetMonitorInfoW(MonitorFromWindow(window, 2), ref info) || WindowDisplay.ReadMode(info.Device, -1) is not { } now) return false;
        for (int i = 0; WindowDisplay.ReadMode(info.Device, i) is { } mode; i++) if ((long)mode.Width * mode.Height > (long)now.Width * now.Height) return true;
        return false;
    }

    // Without taking the front or changing the order. Asked and not waited for: a hung game does not hold Sofaro.
    public static bool Fill(nint window, FrameBox screen, int more = 0)
    {
        const uint noOrder = 4, noActivate = 16, noWait = 0x4000;
        return SetWindowPos(window, 0, screen.Left, screen.Top, screen.Width, screen.Height + more, noOrder | noActivate | noWait);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Info { public int Size; public FrameBox Screen, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Named { public int Size; public FrameBox Screen, Work; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint monitor, ref Named info);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, int nearest);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref Info info);
    [DllImport("user32")] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out FrameBox box);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
