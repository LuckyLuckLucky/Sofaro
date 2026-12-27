using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// What a watcher is told. Process and Signals are handles it inherited, so they mean the right objects however late it comes:
// Windows gives no number of a process away again while a handle to it is open. Again: what to start if the watched one fails.
public sealed record WatchOrder(string Run, long Process, long[] Signals, int Pid, long Created, RendererChoice Choice, bool Known,
    string Card, string Folder, string Exe, string[] Again);

[JsonSerializable(typeof(WatchOrder))]
internal sealed partial class WatchJson : JsonSerializerContext;

// What a watched Sofaro says: enough pictures were drawn, it is closing, its own code has the main thread, a game starts or runs.
// The first two are said once and stay. The names are for the watched one.
[SupportedOSPlatform("windows")]
public sealed class RendererSignals(string run) : IDisposable
{
    // In this order the watcher gets them.
    internal EventWaitHandle[] All { get; } = [.. new[] { "good", "closing", "busy", "game" }.Select(name => new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\Sofaro-{run}-{name}"))];

    public void SayGood() => All[0].Set();
    public void SayClosing() => All[1].Set();
    public void SayBusy(bool busy) => Say(All[2], busy);
    public void SayGame(bool game) => Say(All[3], game);
    private static void Say(EventWaitHandle signal, bool yes) => _ = yes ? signal.Set() : signal.Reset();

    internal static string Watching(string run) => $@"Local\Sofaro-{run}-watcher";

    // The name goes away with the last program that has it open, so it is never kept open here.
    public static bool HasWatcher(string run)
    {
        if (!EventWaitHandle.TryOpenExisting(Watching(run), out var found)) return false;
        found.Dispose();
        return true;
    }

    public void Dispose()
    {
        foreach (var signal in All) signal.Dispose();
    }
}

[SupportedOSPlatform("windows")]
public static class RendererWatcher
{
    private const int Second = 1000, ListensMs = 10_000;

    // Starts Sofaro with another renderer, and its watcher. False: neither runs, and this Sofaro goes on as it is.
    // The new one sleeps until its watcher really watches: there is never a Vulkan or Direct3D 12 that nobody watches.
    public static bool HandOver(string exe, string[] args, string[] watch, string[] again, RendererMark mark, string card,
        string folder, RendererFile file, Action<string> log, int listensMs = ListensMs)
    {
        var (run, choice, _, known, _) = mark;
        var before = file[choice];
        try
        {
            using var signals = new RendererSignals(run);
            using var next = OwnStart.Create(exe, args, asleep: true);
            try
            {
                if (next.Created == 0 || !file.Set(choice, new(RendererStatus.Trying, Card: card, At: DateTimeOffset.UtcNow, WasGood: known, Process: next.Pid, Created: next.Created)))
                    throw new IOException("The start could not be written down");
                using (var watcher = Watch(next.Process, signals, new(run, 0, [], next.Pid, next.Created, choice, known, card, folder, exe, again), watch))
                {
                    for (long began = Environment.TickCount64; !RendererSignals.HasWatcher(run); Thread.Sleep(10))
                        if (!watcher.Runs || Environment.TickCount64 - began > listensMs) throw new IOException("Its watcher did not come");
                }
                next.Wake();
                return true;
            }
            catch (Exception)
            {
                signals.SayClosing(); // For a watcher that is there already.
                // It has not run a single instruction yet.
                End(next.Process, next.Pid, next.Created);
                throw;
            }
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
        {
            log($"No start with {choice}: {error.Message}");
            file.Set(choice, before);
            return false;
        }
    }

    // A watcher for the Sofaro that asks. The one from the start is gone. As long as the returned one runs, no other is needed.
    public static IDisposable WatchMe(string exe, string[] watch, string[] again, RendererSignals signals, RendererChoice choice, bool known, string run, string card, string folder)
    {
        using var own = OwnStart.InheritableSelf();
        return Watch(own, signals, new(run, 0, [], Environment.ProcessId, OwnStart.CreatedAt(own), choice, known, card, folder, exe, again), watch);
    }

    public static bool Lives(IDisposable? watcher) => watcher is OwnStart { Runs: true };

    private static OwnStart Watch(SafeFileHandle process, RendererSignals signals, WatchOrder order, string[] args)
    {
        using var target = OwnStart.Inheritable(process);
        List<SafeFileHandle> given = [];
        try
        {
            foreach (var signal in signals.All) given.Add(OwnStart.Inheritable(signal.SafeWaitHandle));
            order = order with { Process = target.DangerousGetHandle(), Signals = [.. given.Select(g => (long)g.DangerousGetHandle())] };
            return OwnStart.Create(order.Exe, [.. args, RendererArguments.Prefix + "watch=" + JsonSerializer.Serialize(order, WatchJson.Default.WatchOrder)], false, [target, .. given]);
        }
        finally { foreach (var signal in given) signal.Dispose(); }
    }

    // The whole life of a watcher. It opens no window, no library and nothing of a game.
    public static (WatchStep Step, RendererReason Reason) Run(string text, Action<string> log)
    {
        var order = JsonSerializer.Deserialize(text, WatchJson.Default.WatchOrder)!;
        // One watcher for one Sofaro. Two would both start a new one.
        using var here = new EventWaitHandle(false, EventResetMode.ManualReset, RendererSignals.Watching(order.Run), out bool first);
        if (!first)
        {
            log("Another watcher is there");
            return (WatchStep.Leave, default);
        }
        using var process = new SafeFileHandle((nint)order.Process, true);
        using var ended = Waits(new SafeWaitHandle(process.DangerousGetHandle(), false));
        var signals = order.Signals.Select(signal => Waits(new SafeWaitHandle((nint)signal, true))).ToArray(); // Until this process ends.
        var (good, closing, busy, game) = (signals[0], signals[1], signals[2], signals[3]);
        var watch = new RendererWatch(Environment.TickCount64, order.Known);
        nint window = 0;
        bool isGood = false, isClosing = false, inFront = true;
        while (true)
        {
            long began = Environment.TickCount64;
            bool same = Is(process, order.Pid, order.Created);
            bool? answers = null;
            // Before and after the question: a long call can end in between, and then it still was the reason.
            bool isBusy = busy.WaitOne(0);
            if (same && isGood && !isClosing)
            {
                if (window == 0 || !Belongs(window, order.Pid)) window = Window(order.Pid);
                if (window != 0) answers = SendMessageTimeoutW(window, 0, 0, 0, 2, 900, out _) != 0; // WM_NULL, SMTO_ABORTIFHUNG
            }
            isBusy |= busy.WaitOne(0);
            // After the end nobody can tell any more.
            if (same && !ended.WaitOne(0)) inFront = InFront(order.Pid);
            int? code = same && ended.WaitOne(0) ? Code(process) : null;
            isGood |= same && good.WaitOne(0);
            isClosing |= same && closing.WaitOne(0);
            var (step, reason) = watch.Tick(Environment.TickCount64, new(!same, code, isGood, isClosing, answers, GetSystemMetrics(0x2000) != 0, isBusy, game.WaitOne(0))); // SM_SHUTTINGDOWN
            if (step == WatchStep.Wait)
            {
                WaitHandle[] news = [ended, .. isGood ? Array.Empty<WaitHandle>() : [good], .. isClosing ? Array.Empty<WaitHandle>() : [closing]];
                WaitHandle.WaitAny(news, (int)Math.Clamp(Second - (Environment.TickCount64 - began), 0, Second));
                continue;
            }
            log($"{step} {reason}, exit code {code?.ToString("X8") ?? "none"}");
            if (step == WatchStep.Leave) return (step, reason);
            if (code == null) End(process, order.Pid, order.Created);
            // Only now: its library is free, and it cannot write over this any more. After ten seconds without an end nobody can wait longer.
            if (!ended.WaitOne(10 * Second)) log("Still not ended");
            var file = new RendererFile(order.Folder);
            if (!file.Set(order.Choice, new(RendererStatus.Failed, reason, order.Card, DateTimeOffset.UtcNow))) log("Not written down");
            if (step == WatchStep.Replace) Again(order, reason, inFront, log);
            return (step, reason);
        }
    }

    // One Sofaro, with OpenGL. A start that Windows refuses is tried again, one that worked never.
    private static void Again(WatchOrder order, RendererReason reason, bool inFront, Action<string> log)
    {
        for (int left = 3; left > 0; left--)
        {
            try
            {
                using var next = OwnStart.Create(order.Exe, [.. order.Again, RendererArguments.Failed(order.Choice, reason, inFront)]);
                next.ToFront();
                log($"Started again as {next.Pid}");
                return;
            }
            catch (Win32Exception error)
            {
                log($"Not started again: {error.Message}");
                Thread.Sleep(Second);
            }
        }
    }

    // A plain start of Sofaro after this one. It waits for the end of this one before it opens the library.
    public static void StartNext(string exe, string[] args)
    {
        using var own = OwnStart.InheritableSelf();
        using var next = OwnStart.Create(exe, [.. args, $"{RendererArguments.Prefix}after={Environment.ProcessId},{OwnStart.CreatedAt(own)}{(InFront(Environment.ProcessId) ? ",front" : "")}"]);
        next.ToFront();
    }

    // True: the one before was in front.
    public static bool WaitFor(string? before)
    {
        if (before?.Split(',') is not [var id, var at, .. var rest]) return false;
        Wait(id, at);
        return rest is ["front"];
    }

    private static void Wait(string id, string at)
    {
        if (!int.TryParse(id, out int pid) || !long.TryParse(at, out long created)) return;
        using var process = OpenProcess(0x101000, false, pid); // SYNCHRONIZE, PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid || !Is(process, pid, created)) return;
        using var ended = Waits(new SafeWaitHandle(process.DangerousGetHandle(), false));
        ended.WaitOne(RendererWatch.ClosingMs + 3 * Second); // By then its watcher has ended it.
    }

    // Whether the Sofaro of a record still runs.
    public static bool Runs(RendererRecord record)
    {
        using var process = OpenProcess(0x101000, false, record.Process);
        if (process.IsInvalid || !Is(process, record.Process, record.Created)) return false;
        using var ended = Waits(new SafeWaitHandle(process.DangerousGetHandle(), false));
        return !ended.WaitOne(0);
    }

    // Number and creation time together name one process, for ever.
    private static bool Is(SafeFileHandle process, int pid, long created) => created != 0 && GetProcessId(process) == pid && OwnStart.CreatedAt(process) == created;

    // The only way to end another Sofaro. The open handle pins the process, so the one that is checked is the one that ends.
    private static void End(SafeFileHandle process, int pid, long created)
    {
        if (pid != Environment.ProcessId && Is(process, pid, created)) TerminateProcess(process, 1);
    }

    private static int Code(SafeFileHandle process) => GetExitCodeProcess(process, out int code) ? code : 0;

    private static EventWaitHandle Waits(SafeWaitHandle handle)
    {
        var wait = new EventWaitHandle(false, EventResetMode.ManualReset);
        wait.SafeWaitHandle.Dispose();
        wait.SafeWaitHandle = handle;
        return wait;
    }

    private static bool Belongs(nint window, int pid) => GetWindowThreadProcessId(window, out int owner) != 0 && owner == pid;

    // Also when nothing is in front, as during a start, or the copy that Windows shows of a window that hangs. Then the new one belongs there.
    public static bool InFront(int pid)
    {
        nint front = GetForegroundWindow();
        if (front == 0 || Belongs(front, pid)) return true;
        var name = new char[16];
        return new string(name, 0, GetClassNameW(front, name, name.Length)) == "Ghost";
    }

    // The main window. It is remembered, because Windows shows a copy of its own in place of one that hangs.
    private static nint Window(int pid)
    {
        nint found = 0;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, 4) != 0 || !Belongs(window, pid)) return true; // GW_OWNER
            found = window;
            return false;
        }, 0);
        return found;
    }

    private delegate bool Callback(nint window, nint data);
    [DllImport("user32")] private static extern bool EnumWindows(Callback callback, nint data);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern nint GetWindow(nint window, uint relation);
    [DllImport("user32")] private static extern int GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32")] private static extern nint SendMessageTimeoutW(nint window, uint message, nint w, nint l, uint flags, uint ms, out nint result);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, [Out] char[] name, int size);
    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("kernel32")] private static extern SafeFileHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32")] private static extern int GetProcessId(SafeFileHandle process);
    [DllImport("kernel32")] private static extern bool GetExitCodeProcess(SafeFileHandle process, out int code);
    [DllImport("kernel32")] private static extern bool TerminateProcess(SafeFileHandle process, uint code);
}
