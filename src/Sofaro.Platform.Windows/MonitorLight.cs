using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// The brightness of the screen that shows this window, over the cable of the screen itself (DDC/CI). After Lumen (Native.cs). Many televisions do
// not answer, and an answer can take half a second. It has the form of a volume, so VolumeControl looks after the waiting and the newest wish.
[SupportedOSPlatform("windows")]
public sealed class MonitorLight(nint window) : IVolume
{
    public Volume? Read() => With((screen, id) => Current(screen, id));

    public Volume? Set(Volume wanted) => With((screen, id) =>
    {
        // Another screen by now.
        if (id != wanted.Device || !GetMonitorBrightness(screen, out uint least, out _, out uint most) || most <= least) return Current(screen, id);
        SetMonitorBrightness(screen, least + (uint)Math.Round((most - least) * Math.Clamp(wanted.Percent, 0, 100) / 100.0));
        // Some answer with the old value for a moment. What was accepted is what counts.
        return wanted with { Muted = false };
    });

    private static Volume? Current(nint screen, string id) =>
        GetMonitorBrightness(screen, out uint least, out uint now, out uint most) && most > least && now >= least && now <= most ? new((int)Math.Round((now - least) * 100.0 / (most - least)), false, id) : null;

    private Volume? With(Func<nint, string, Volume?> use)
    {
        nint monitor = MonitorFromWindow(window, 2);
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint count) || count is 0 or > 16) return null;
        var screens = new Screen[count];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, screens)) return null;
        // Two screens behind one picture: nobody knows which one is meant.
        try { return count == 1 ? use(screens[0].Handle, $"{monitor}") : null; }
        finally { DestroyPhysicalMonitors(count, screens); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct Screen
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
    }

    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, int nearest);
    [DllImport("dxva2")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);
    [DllImport("dxva2", CharSet = CharSet.Unicode)] private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] Screen[] screens);
    [DllImport("dxva2", CharSet = CharSet.Unicode)] private static extern bool DestroyPhysicalMonitors(uint count, Screen[] screens);
    [DllImport("dxva2")] private static extern bool GetMonitorBrightness(nint screen, out uint least, out uint now, out uint most);
    [DllImport("dxva2")] private static extern bool SetMonitorBrightness(nint screen, uint value);
}
