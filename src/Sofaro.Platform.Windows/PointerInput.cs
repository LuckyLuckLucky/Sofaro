using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

public readonly record struct PointerArea(int Left, int Top, int Right, int Bottom);

// What the pointer needs of Windows. Tests bring their own.
public interface IPointerDevice
{
    nint Front();
    // The window that would get a click at this point. Not always the one in front: a message can lie over it, or it is on the other screen.
    nint At(int x, int y);
    (int X, int Y)? Place();
    PointerArea? AreaOf(nint window);
    // The keyboard on the screen that comes with Windows.
    bool IsKeys(nint window) => false;
    // The mouse button that is meant, as Windows sees it, whoever pressed it.
    bool IsDown(bool right);
    void Send(PointerInput.Input[] all);
    void Move(int x, int y);
}

/// <summary>Uses the real pointer of Windows as a mouse would, for a program that knows no controller. Owns says whether a window belongs to the program
/// Sofaro has started. Everything goes only to such a window: it has to be in front, and for a click and the wheel it also has to be the one under the
/// pointer, because that is the one Windows gives them to. The pointer stays inside of it. Whatever is pressed is let go as soon as anything of that ends,
/// and again until Windows says that it is up: a question of Windows for more rights refuses the first try without a word. The keyboard of Windows is the
/// one foreign window that may be clicked: the player has opened it with Y. Keys opens and closes it.</summary>
[SupportedOSPlatform("windows")]
public sealed class PointerInput(Func<nint, bool> owns, IPointerDevice? device = null, Action? keys = null) : IDisposable
{
    // INPUT with its MOUSEINPUT, as it lies in memory on 64 bits: the mouse begins at 8, because it holds a pointer. Windows refuses all of it when
    // the size is wrong.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    public struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int Data;
        [FieldOffset(20)] public uint Flags;
        [FieldOffset(24)] public uint Time;
        [FieldOffset(32)] public nuint Extra;
    }

    private const uint LeftDown = 2, LeftUp = 4, RightDown = 8, RightUp = 0x10, SideDown = 0x80, SideUp = 0x100, Wheel = 0x800;
    private const int SideBack = 1;
    private readonly PadPointer pointer = new();
    private readonly IPointerDevice device = device ?? new Mouse();
    private bool running, begun;
    private bool left, right; // Pressed by us, and not yet up for sure.
    private bool leftGoes, rightGoes; // Let go, and Windows has not said yet that it is up.

    // Once per frame. Null: no controller is there. True: the player wants to leave the program.
    public bool Tick(PadHeld? held, double seconds, int height)
    {
        if (!begun)
        {
            // An earlier Sofaro can have ended while it held one of them down.
            begun = true;
            (left, right) = (device.IsDown(false), device.IsDown(true));
            (leftGoes, rightGoes) = (left, right);
        }
        LetGo();
        var front = device.Front();
        if (held is not { } now || front == 0 || !owns(front) || device.AreaOf(front) is not { } area || area.Right - area.Left < 3 || area.Bottom - area.Top < 3 || device.Place() is not var (x, y))
        {
            Stop();
            return false;
        }
        // It begins in the middle when it stands somewhere else, for example on the other screen.
        bool inside = Inside(x, y, area);
        if (!running && !inside) (x, y) = ((area.Left + area.Right) / 2, (area.Top + area.Bottom) / 2);
        var step = pointer.Tick(now, seconds, height);
        int toX = Math.Clamp(x + step.X, area.Left + 1, area.Right - 2), toY = Math.Clamp(y + step.Y, area.Top + 1, area.Bottom - 2);
        // Straight to the point, not a push: Windows would make that faster or slower by its own settings.
        if (step.X != 0 || step.Y != 0 || !running && !inside) device.Move(toX, toY);
        else (toX, toY) = (x, y);
        running = true;
        List<Input> all = [];
        // Letting go never needs to ask. Everything else goes to the window that lies under the pointer.
        if (step.Left == false && left) leftGoes = true;
        if (step.Right == false && right) rightGoes = true;
        if (step.Wheel != 0 || step.Left == true || step.Right == true || step.Back)
        {
            var under = device.At(toX, toY);
            if (under != 0 && (owns(under) || device.IsKeys(under)))
            {
                if (step.Wheel != 0) all.Add(new() { Data = step.Wheel, Flags = Wheel });
                if (step.Left == true && !leftGoes) all.Add(new() { Flags = LeftDown });
                if (step.Right == true && !rightGoes) all.Add(new() { Flags = RightDown });
                left |= step.Left == true && !leftGoes;
                right |= step.Right == true && !rightGoes;
                // The button at the side of a mouse. Every browser takes it as "back", and no page can write it into a text.
                if (step.Back) all.AddRange([new() { Data = SideBack, Flags = SideDown }, new() { Data = SideBack, Flags = SideUp }]);
            }
        }
        if (all.Count > 0) device.Send([.. all]);
        LetGo(first: true);
        if (step.Keys) keys?.Invoke();
        return step.Close;
    }

    private static bool Inside(int x, int y, PointerArea area) => x > area.Left && x < area.Right - 1 && y > area.Top && y < area.Bottom - 1;

    private void Stop()
    {
        if (running) pointer.Release();
        running = false;
        (leftGoes, rightGoes) = (left, right);
        LetGo(first: true);
    }

    // First: the button was let go just now, so it is sent in any case. After that only as long as Windows still holds it down.
    private void LetGo(bool first = false)
    {
        if (leftGoes) One(ref left, ref leftGoes, right: false, LeftUp);
        if (rightGoes) One(ref right, ref rightGoes, right: true, RightUp);

        void One(ref bool pressed, ref bool goes, bool right, uint up)
        {
            if (!first && !device.IsDown(right)) (pressed, goes) = (false, false);
            else device.Send([new() { Flags = up }]);
        }
    }

    // The next frame does not come any more, so a refused release is tried for a moment here.
    public void Dispose()
    {
        Stop();
        for (int i = 0; i < 10 && (left || right); i++)
        {
            if (i > 0) Thread.Sleep(20);
            LetGo();
        }
    }

    private sealed class Mouse : IPointerDevice
    {
        // Who has swapped the two buttons in Windows gets a click with the right one.
        private static bool Swapped => GetSystemMetrics(23) != 0;

        public bool IsKeys(nint window) => TouchKeyboard.Is(window);
        public nint Front() => GetForegroundWindow();
        public nint At(int x, int y) => GetAncestor(WindowFromPoint(new() { X = x, Y = y }), 2);
        public (int X, int Y)? Place() => GetCursorPos(out var at) ? (at.X, at.Y) : null;
        public PointerArea? AreaOf(nint window) => GetWindowRect(window, out var area) ? area : null;
        public bool IsDown(bool right) => (GetAsyncKeyState(right != Swapped ? 2 : 1) & 0x8000) != 0;
        public void Move(int x, int y) => SetCursorPos(x, y);

        public void Send(Input[] all)
        {
            if (Swapped)
                all = [.. all.Select(one => one with { Flags = one.Flags switch { LeftDown => RightDown, LeftUp => RightUp, RightDown => LeftDown, RightUp => LeftUp, var other => other } })];
            _ = SendInput((uint)all.Length, all, Marshal.SizeOf<Input>());
        }

        private struct Point { public int X, Y; }
        [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32")] private static extern nint GetForegroundWindow();
        [DllImport("user32")] private static extern nint WindowFromPoint(Point at);
        [DllImport("user32")] private static extern nint GetAncestor(nint window, uint kind);
        [DllImport("user32")] private static extern bool GetCursorPos(out Point at);
        [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32")] private static extern bool GetWindowRect(nint window, out PointerArea area);
        [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32")] private static extern int GetSystemMetrics(int what);
    }
}
