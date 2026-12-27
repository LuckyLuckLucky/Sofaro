using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Sofaro.Platform.Windows;

// The keyboard on the screen that comes with Windows, for a page that knows no controller. What is typed there goes from Windows to the page, and
// Sofaro never sees it. After Lumen (Native.cs).
[SupportedOSPlatform("windows")]
public static class TouchKeyboard
{
    [ComImport, Guid("37c994e7-432b-4834-a2f7-dce1f13b834b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITip { void Toggle(nint window); }

    private static readonly Guid Tip = new("4ce576fa-83dc-4F88-951c-9d0782b4e376");
    private static readonly string[] Programs = ["TextInputHost.exe", "TabTip.exe"];
    private static string Program => Path.Combine(Environment.GetEnvironmentVariable("CommonProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "microsoft shared", "ink", "TabTip.exe");

    // Opens or closes it. On a worker: its program can need a moment to start. False: this Windows has none.
    public static bool Toggle()
    {
        for (int i = 0; i < 2; i++)
        {
            try
            {
                var tip = (ITip)Activator.CreateInstance(Type.GetTypeFromCLSID(Tip, true)!)!;
                try { tip.Toggle(GetDesktopWindow()); }
                finally { Marshal.ReleaseComObject(tip); }
                return true;
            }
            catch (Exception error) when (error is COMException or InvalidCastException && i == 0)
            {
                if (!File.Exists(Program)) return false;
                try { Process.Start(new ProcessStartInfo(Program) { UseShellExecute = true })?.Dispose(); }
                catch (System.ComponentModel.Win32Exception) { return false; }
                Thread.Sleep(500);
            }
            catch (Exception error) when (error is COMException or InvalidCastException) { }
        }
        return false;
    }

    // A window of this keyboard, by its program and the place that only Windows can write to.
    public static bool Is(nint window)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out int pid) == 0 || pid == 0) return false;
        using var process = GameProcess.Open(pid, limitedOnly: true);
        return process?.Image() is { } path && Programs.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) &&
            (WindowsGameTracker.Inside(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path) || string.Equals(path, Program, StringComparison.OrdinalIgnoreCase));
    }

    [DllImport("user32")] private static extern nint GetDesktopWindow();
    [DllImport("user32")] private static extern int GetWindowThreadProcessId(nint window, out int pid);
}
