using System.Diagnostics;
using System.Runtime.InteropServices;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

public readonly record struct WindowOwner(nint Window, ProcessKey Process);

// Finds and activates the window of the running game. Windows reuses window handles and process ids,
// so a window counts only while its process id and creation time belong to a live tracked process.
public sealed class GameWindow(nint own)
{
    private WindowOwner? remembered;

    /// <summary>The window of the game that was in front at the last look, 0 for every other. The ghost of a hung one does not count.</summary>
    public nint InFront { get; private set; }

    // The observed foreground. A verified game window is remembered for the way back.
    public Front Foreground(ProcessKey[] live)
    {
        var window = GetForegroundWindow();
        InFront = 0;
        if (window == own) return Front.Sofaro;
        if (Owner(window) is not { } owner || !live.Contains(owner.Process))
            return IsGhost(window, live) ? Front.Game : Front.Other;
        remembered = owner;
        InFront = window;
        return Front.Game;
    }

    // Whether a window belongs to the running game or app.
    public static bool IsOf(nint window, ProcessKey[] live) => Owner(window) is { } owner && live.Contains(owner.Process);

    // Windows covers a window that hangs for some seconds with a ghost window of its own process. Without
    // this the shortcut would be dead exactly when a game hangs.
    private bool IsGhost(nint window, ProcessKey[] live)
    {
        if (remembered is not { } game || !live.Contains(game.Process) || !IsHungAppWindow(game.Window)) return false;
        var name = new char[16];
        return new string(name, 0, GetClassNameW(window, name, name.Length)) == "Ghost" &&
            Owner(game.Window) == game && Covers(window, game.Window);
    }

    // Another program can hang at the same time. The ghost of this game lies exactly over its window and
    // carries its title. A game without a title cannot be told apart, so its ghost does not count.
    private static bool Covers(nint ghost, nint game)
    {
        if (!GetWindowRect(ghost, out var a) || !GetWindowRect(game, out var b) || a != b) return false;
        return IsGhostTitle(Title(ghost), Title(game));
    }

    // Windows adds "(Not Responding)" in its own language.
    internal static bool IsGhostTitle(string ghost, string game) => game.Length > 0 &&
        ghost.StartsWith(game + " (", StringComparison.Ordinal) && ghost.EndsWith(')') &&
        !ghost.AsSpan(game.Length + 2).Contains('(');

    private static string Title(nint window)
    {
        var text = new char[512];
        return new(text, 0, GetWindowTextW(window, text, text.Length));
    }

    public void Forget() => (remembered, InFront) = (null, 0);

    // The game had a window that was in front, and now none of its programs has one, not even a minimised one. Longer: it ran before
    // Sofaro was started, or for so long already that it should have had one.
    public bool Gone(ProcessKey[] live, bool longer) => (remembered != null || longer) && live.Length > 0 && Seen() == null && Candidates(live).Count == 0;

    // Windows has asked it for five seconds without an answer. It can be hidden behind its ghost.
    public bool Hung(ProcessKey[] live) => remembered is { } game && live.Contains(game.Process) && IsHungAppWindow(game.Window);

    /// <summary>The game has finished going behind. Asked in every picture while the menu lies over it, looked up ten times a second. A game that leaves its own full
    /// screen gives up its place above everything, and Windows puts it on top of all other windows then: over the menu, which came to the front a moment before. So the
    /// menu is lifted again. Held in the middle of that the game stood over it as a still picture, and once it never came back (Dolphin 2609 with Direct3D 11,
    /// 2026-12-27). Windows reports that kind of full screen only for Direct3D, so the sizes have to be calm for a while too. Holds: only a game that is to be held has to
    /// answer. The question can take a moment out of our own picture.</summary>
    public bool Settled(long now, bool holds)
    {
        const int lookMs = 100, calmMs = 500;
        if (now - looked < lookMs) return calm;
        looked = now;
        if (Seen() is not { } seen) return calm = false; // The player came from its window, and that one is gone: nobody can ask it.
        const int exclusive = 3, abortIfHung = 2, waitMs = 30, topmost = 8, noSize = 1, noMove = 2, noActivate = 16;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfoW(MonitorFromWindow(own, 2), ref info);
        GetWindowRect(seen.Window, out var box);
        var view = (box, info.Screen, IsIconic(seen.Window));
        bool left = !(SHQueryUserNotificationState(out int state) == 0 && state == exclusive);
        if (left && !view.Item3 && Above(seen.Window))
        {
            left = false;
            // Still above everything: it is not done yet, or it wants to be there.
            if ((GetWindowLongPtrW(seen.Window, -20) & topmost) == 0) SetWindowPos(own, 0, 0, 0, 0, 0, noMove | noSize | noActivate);
        }
        if (!left || since == null || view != before) (since, before) = (left ? now : null, view);
        if (!holds || since is not { } from || now - from < calmMs) return calm = false;
        calm = !IsHungAppWindow(seen.Window) && SendMessageTimeoutW(seen.Window, 0, 0, 0, abortIfHung, waitMs, out _) != 0;
        if (!calm) looked = now + 5 * lookMs; // A busy one is not asked ten times a second.
        return calm;
    }

    // Whether this window lies over ours. Both change their places while it is looked at, so there is an end to it.
    private bool Above(nint window)
    {
        const uint next = 3; // The one above.
        var one = GetWindow(own, next);
        for (int i = 0; one != 0 && i < 1000; i++, one = GetWindow(one, next)) if (one == window) return true;
        return false;
    }

    // No menu lies over it any more.
    public void Unsettled() => (looked, since, calm) = (0, null, false);

    private long looked;
    private long? since; // Since when nothing has changed.
    private bool calm;
    private (Bounds Window, Bounds Screen, bool Small) before;

    // It was seen in front, so it counts even if another window owns it. It must still be there.
    private WindowOwner? Seen() => remembered is { } seen && IsWindowVisible(seen.Window) && Owner(seen.Window) == seen ? seen : null;

    // Null means there is no window that is certainly the game's. The caller watches Foreground for the
    // result, because the return values of the calls prove nothing.
    public string? BringToFront(ProcessKey[] live)
    {
        if (Choose(Seen(), Candidates(live), live) is not { } target || Owner(target.Window) != target) return null;
        var clock = Stopwatch.StartNew();
        bool minimised = IsIconic(target.Window);
        // Async, so a hung game cannot block Sofaro. SW_RESTORE is 9.
        if (minimised) ShowWindowAsync(target.Window, 9);
        double shown = clock.Elapsed.TotalMilliseconds;
        // The window can be gone by now, and its handle can belong to somebody else.
        if (Owner(target.Window) != target) return null;
        bool accepted = SetForegroundWindow(target.Window);
        return FormattableString.Invariant(
            $"minimised={minimised} restore={shown:F1}ms activate={clock.Elapsed.TotalMilliseconds - shown:F1}ms accepted={accepted}");
    }

    // The remembered window, else the only one there is. Never a guess between several.
    internal static WindowOwner? Choose(WindowOwner? remembered, IReadOnlyList<WindowOwner> candidates, ProcessKey[] live)
    {
        if (remembered is { } known && live.Contains(known.Process)) return known;
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private List<WindowOwner> Candidates(ProcessKey[] live)
    {
        List<WindowOwner> found = [];
        EnumWindows((window, _) =>
        {
            // GW_OWNER is 4. Dialogs and tool windows belong to another window.
            if (window != own && IsWindowVisible(window) && GetWindow(window, 4) == 0 &&
                Owner(window) is { } owner && live.Contains(owner.Process)) found.Add(owner);
            return true;
        }, 0);
        return found;
    }

    private static WindowOwner? Owner(nint window)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out int pid) == 0 || pid == 0) return null;
        using var process = GameProcess.Open(pid, limitedOnly: true);
        return process == null || process.End() != null ? null : new(window, process.Key);
    }

    private delegate bool Callback(nint window, nint data);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern bool ShowWindowAsync(nint window, int command);
    private record struct Bounds(int Left, int Top, int Right, int Bottom);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    // Reads the title of another program without asking it, so a hung one does not block.
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, [Out] char[] text, int size);
    [DllImport("user32")] private static extern bool IsHungAppWindow(nint window);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeoutW(nint window, uint message, nint w, nint l, uint flags, uint milliseconds, out nint result);
    [DllImport("shell32")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, int nearest);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Bounds Screen, Work; public uint Flags; }
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, [Out] char[] name, int size);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern nint GetWindow(nint window, uint relation);
    [DllImport("user32")] private static extern bool EnumWindows(Callback callback, nint data);
    [DllImport("user32")] private static extern int GetWindowThreadProcessId(nint window, out int pid);
}
