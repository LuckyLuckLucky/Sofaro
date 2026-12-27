using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// Ends the running game: politely first, by force only after the player confirmed it. Both work only on tracked processes
// that are the game itself. Windows reuses process ids, so the creation time is checked as well.
public static class GameClose
{
    private const int QueryLimitedInformation = 0x1000, Terminate = 1;

    // In the game's own folder, or the emulator it is played with. A path that cannot be read proves nothing.
    // Never a browser or a launcher, wherever it lies: closing it would hit something else of the player.
    // Only a web app is a browser itself. Live holds nothing but what Sofaro started for it, never a window that the player opened.
    internal static bool Belongs(Game game, string? path) => path != null && (WebApps.Is(game.Id)
        ? string.Equals(Path.GetFileName(path), WebApps.ProgramOf(game.Id), StringComparison.OrdinalIgnoreCase)
        : !BesideGame.Listed(path) && WindowsGameTracker.Matches(game, path));

    // What belongs to the game, and not what it has only opened: a launcher, a browser or a chat.
    public static ProcessKey[] OfGame(Game game, ProcessKey[] live, ProcessKey[]? sure = null) => Own(game, live, sure);

    // Sure: what the tracker knows to be the game itself, also when its file lies somewhere else (WindowsGameTracker.Itself).
    private static ProcessKey[] Own(Game game, ProcessKey[] live, ProcessKey[]? sure) => [.. live.Where(key =>
    {
        using var process = GameProcess.Open(key.Pid, limitedOnly: true);
        return process != null && process.Key == key && process.Image() is { } path && (Belongs(game, path) || sure?.Contains(key) == true && !BesideGame.Listed(path));
    })];

    // Enabled: a window behind an open question of the game is disabled and must not be closed past it.
    internal readonly record struct Seen(WindowOwner Owner, bool Enabled, bool Console);

    // Returns how many windows were asked. None means the game cannot be asked. Nothing here waits for the game.
    public static int Ask(Game game, ProcessKey[] live, nint own, ProcessKey[]? sure = null)
    {
        live = Own(game, live, sure);
        List<Seen> seen = [];
        EnumWindows((window, _) =>
        {
            // GW_OWNER is 4. Dialogs and tool windows belong to another window.
            if (window != own && IsWindowVisible(window) && GetWindow(window, 4) == 0 && Owner(window) is { } owner)
                seen.Add(new(new(window, owner), IsWindowEnabled(window), IsConsole(window)));
            return true;
        }, 0);
        // WM_CLOSE is 0x10. It is posted, so a game that hangs cannot block Sofaro.
        return Choose(seen, live).Count(window => PostMessageW(window, 0x10, 0, 0));
    }

    // Every main window, because an emulator can have one for the picture and one for itself.
    // Not a console: Windows ends its program by force some seconds after such a request.
    internal static nint[] Choose(IEnumerable<Seen> windows, ProcessKey[] live) =>
        [.. windows.Where(w => w.Enabled && !w.Console && live.Contains(w.Owner.Process)).Select(w => w.Owner.Window)];

    // Returns how many processes of the game could not be ended. Without any there was nothing to end, which counts as one.
    public static int Force(Game game, ProcessKey[] live, ProcessKey[]? sure = null) => Own(game, live, sure) is { Length: > 0 } own ? own.Count(key => !End(key)) : 1;

    private static bool End(ProcessKey key)
    {
        if (key.Pid == Environment.ProcessId) return false;
        // The open handle pins the process, so the one that is checked is the one that ends.
        using var process = OpenProcess(QueryLimitedInformation | Terminate, false, key.Pid);
        return !process.IsInvalid && Key(process, key.Pid) == key && TerminateProcess(process, 1);
    }

    private static ProcessKey? Owner(nint window)
    {
        if (GetWindowThreadProcessId(window, out int pid) == 0 || pid == 0) return null;
        using var process = GameProcess.Open(pid, limitedOnly: true);
        return process == null || process.End() != null ? null : process.Key;
    }

    private static ProcessKey? Key(SafeFileHandle process, int pid) =>
        GetProcessTimes(process, out var created, out _, out _, out _) ? new(pid, DateTime.FromFileTimeUtc(created)) : null;

    private static bool IsConsole(nint window)
    {
        var name = new char[32];
        return new string(name, 0, GetClassNameW(window, name, name.Length)) is "ConsoleWindowClass" or "PseudoConsoleWindow";
    }

    private delegate bool Callback(nint window, nint data);
    [DllImport("user32")] private static extern bool EnumWindows(Callback callback, nint data);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32")] private static extern nint GetWindow(nint window, uint relation);
    [DllImport("user32")] private static extern int GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, [Out] char[] name, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    [DllImport("kernel32")] private static extern SafeFileHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32")] private static extern bool GetProcessTimes(SafeFileHandle process, out long created, out long ended, out long kernel, out long user);
    [DllImport("kernel32")] private static extern bool TerminateProcess(SafeFileHandle process, uint code);
}
