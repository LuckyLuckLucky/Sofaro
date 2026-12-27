using System.Runtime.InteropServices;

namespace Sofaro.Platform.Windows;

public enum FocusResult { Plain, AfterInput, Refused }

public static class WindowFocus
{
    // MOUSEINPUT is the largest member of the native INPUT union.
    [StructLayout(LayoutKind.Sequential)]
    internal struct INPUT
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseInput
    {
        public int Dx, Dy;
        public uint MouseData, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32")]
    private static extern uint SendInput(uint count, in INPUT input, int size);

    [DllImport("user32")]
    private static extern bool SetForegroundWindow(nint window);

    public static FocusResult BringToFront(nint window)
    {
        if (SetForegroundWindow(window)) return FocusResult.Plain;

        // INPUT_MOUSE is zero. Leave all movement and button flags clear.
        INPUT emptyMouse = default;
        var sent = SendInput(1, in emptyMouse, Marshal.SizeOf<INPUT>());
        var granted = SetForegroundWindow(window);
        return sent == 1 && granted ? FocusResult.AfterInput : FocusResult.Refused;
    }

    // The window the user really sees in front. An active window of our own thread can lie behind it.
    public static bool InFront(nint window) => window != 0 && GetForegroundWindow() == window;

    // The program whose window is in front, without its ending. Empty when nobody can say it, null when it is this window.
    public static string? FrontProgram(nint own)
    {
        var front = GetForegroundWindow();
        if (front == own) return null;
        if (front == 0 || GetWindowThreadProcessId(front, out int pid) == 0 || pid <= 0) return "";
        using var process = GameProcess.Open(pid, limitedOnly: true);
        return Path.GetFileNameWithoutExtension(process?.Image()) ?? "";
    }

    // When keyboard or mouse were used last. Only to see whether it changes.
    public static uint LastInput()
    {
        var last = new LASTINPUTINFO { Size = Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref last) ? last.Time : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public int Size; public uint Time; }

    [DllImport("user32")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO last);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);

    [DllImport("user32")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    public static bool Topmost(nint window, bool enabled)
    {
        const uint noSize = 1, noMove = 2, noActivate = 16;
        return SetWindowPos(window, enabled ? -1 : -2, 0, 0, 0, 0, noSize | noMove | noActivate);
    }
}
