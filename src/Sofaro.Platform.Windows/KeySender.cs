using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// What the sender needs of Windows. Tests bring their own.
public interface IKeyDevice
{
    nint Front();
    // An Xbox controller, null when there is none. The others come from Godot, see KeySender.Feed.
    PadState? Read(long now);
    // Whether the pointer of Windows is to be seen, null when it does not say.
    bool? PointerShown();
    // Whatever pressed it, a person too.
    bool IsDown(PcKey key);
    // Whether this window lets our keys through. A program with more rights does not, and Windows says so to nobody.
    bool Takes(nint window) => window != 0;
    void Send(KeySender.Input[] all);
}

/// <summary>Turns a controller into keys and the mouse for one running game that knows no controller. Windows gives such keys to the window in front, so they go
/// out only while exactly the window that was allowed is in front, asked anew before every step. Allow has to come again and again: when Sofaro hangs, everything is
/// let go by itself. What is let go stays on a list until Windows says that it is up: while a question of Windows or a program with more rights is in front, the first try
/// is lost without a word. It has a thread of its own, because a view that turns with the picture of Sofaro would stutter.</summary>
[SupportedOSPlatform("windows")]
public sealed class KeySender : IDisposable
{
    // INPUT as it lies in memory on 64 bits, with its MOUSEINPUT and its KEYBDINPUT on the same place. Windows refuses all of it when the size is wrong.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    public struct Input
    {
        [FieldOffset(0)] public uint Type; // 0 mouse, 1 keyboard.
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int Data;
        [FieldOffset(20)] public uint Flags;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint KeyFlags;
    }

    private const uint Pushed = 1, Wheel = 0x800, Extended = 1, Up = 2, ByScan = 8;
    private const long AllowedFor = 500, FedFor = 500; // Milliseconds. Sofaro says both once a picture.
    private const int LookForPointer = 50;
    private const int Tries = 50; // So often a key is let go again. After that a person holds it.
    private const int OwedFor = 30_000; // Milliseconds after the end of a game.

    private readonly IKeyDevice device;
    private readonly Lock gate = new();
    private readonly ManualResetEventSlim stop = new();
    private readonly Thread? thread;
    private PadKeys? keys;
    private string[] used = []; // Every key this game can get.
    private nint allowed;
    private long allowedAt, fedAt, lookedAt;
    private PadState fed;
    private bool? shown;
    private bool runs, cleaned;
    private readonly HashSet<string> owed = []; // Let go by us, and Windows has not said yet that they are up.
    private int tries;
    private bool fedCounts; // Which of the two was used last: the controller from Godot, or the one of the Xbox.

    public KeySender() : this(new Device())
    {
        thread = new(Run) { IsBackground = true, Name = "Keys", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    internal KeySender(IKeyDevice device) => this.device = device;

    /// <summary>For this game from now on. Null: for none.</summary>
    public void Use(PadSetup? setup, IReadOnlyDictionary<string, string>? game = null)
    {
        lock (gate)
        {
            LetGo();
            keys = setup == null ? null : new(setup, game);
            used = setup == null ? [] : [.. setup.Binds(game).Values.SelectMany(bind => new[] { bind.Key, bind.Held }).Append("mouse1").Append("mouse2").Append("esc").OfType<string>().Distinct()];
            (allowed, cleaned, shown, lookedAt) = (0, false, null, 0);
        }
    }

    /// <summary>The window of the game while it is in front and the menu of Sofaro is closed, otherwise 0. Once a picture.</summary>
    public void Allow(nint window) => Allow(window, Environment.TickCount64);
    internal void Allow(nint window, long now)
    {
        lock (gate)
        {
            (allowed, allowedAt) = (window, now);
            if (window == 0) LetGo();
        }
    }

    /// <summary>A controller that Windows does not read as one of the Xbox, null when there is none. Once a picture. Between two pictures the last word counts.</summary>
    public void Feed(PadState? state) => Feed(state, Environment.TickCount64);
    internal void Feed(PadState? state, long now) { lock (gate) (fed, fedAt) = (state ?? default, state == null ? 0 : now); }

    internal void Step(long now, double seconds)
    {
        lock (gate)
        {
            if (keys == null && owed.Count == 0) return;
            var front = device.Front();
            bool plays = keys != null && allowed != 0 && now - allowedAt <= AllowedFor && front == allowed;
            Settle(front, plays);
            if (!plays || Used(now) is not { } pad)
            {
                LetGo();
                return;
            }
            if (!cleaned)
            {
                // An earlier Sofaro can have ended while it held one of them down.
                cleaned = true;
                Send(new(0, 0, 0, [.. used.Where(id => PcKeys.Of(id) is { Mouse: < 4 } key && device.IsDown(key))], []));
            }
            if (now - lookedAt >= LookForPointer) (shown, lookedAt) = (device.PointerShown(), now);
            runs = true;
            Send(keys!.Tick(pad, seconds, shown));
        }
    }

    // Two controllers can be there, and one of them lies on the table. The one that is used counts, and it stays until it rests while the other one is used.
    private PadState? Used(long now)
    {
        PadState? xbox = device.Read(now), other = fedAt != 0 && now - fedAt <= FedFor ? fed : null;
        fedCounts = Choose(fedCounts ? 1 : 0, [xbox, other]) == 1;
        return fedCounts ? other : xbox;
    }

    /// <summary>Which of these controllers counts, -1 when there is none. Used: the one that did until now.</summary>
    public static int Choose(int used, ReadOnlySpan<PadState?> all)
    {
        bool there = used >= 0 && used < all.Length && all[used] != null;
        if (there && Busy(all[used]!.Value)) return used;
        for (int i = 0; i < all.Length; i++) if (all[i] is { } one && Busy(one)) return i;
        if (there) return used;
        for (int i = 0; i < all.Length; i++) if (all[i] != null) return i;
        return -1;

        // More than an old stick does by itself.
        static bool Busy(PadState pad) => pad.Buttons != 0 || pad.LeftTrigger > .2 || pad.RightTrigger > .2 || Math.Max(Math.Max(Math.Abs(pad.LeftX), Math.Abs(pad.LeftY)), Math.Max(Math.Abs(pad.RightX), Math.Abs(pad.RightY))) > .3;
    }

    private void LetGo()
    {
        if (!runs) return;
        runs = false;
        if (keys == null || keys.Release() is not { IsNothing: false } step) return;
        Send(step);
        owed.UnionWith(step.Up);
        tries = 0;
    }

    // Before a window that takes nothing it would be lost again, and what Windows says about the keys there does not count. Back in the game it is sent once more
    // and is done with: from then on the same key can be pressed anew.
    private void Settle(nint front, bool plays)
    {
        if (owed.Count == 0 || !plays && !device.Takes(front)) return;
        string[] still = [.. owed.Where(id => PcKeys.Of(id) is { Mouse: < 4 } key && device.IsDown(key))];
        if (still.Length > 0) Send(new(0, 0, 0, still, []));
        owed.IntersectWith(still);
        if (plays || ++tries >= Tries) owed.Clear();
    }

    private bool Owes { get { lock (gate) return owed.Count > 0; } }

    private void Send(PadStep step)
    {
        if (step.IsNothing) return;
        List<Input> all = [];
        foreach (var id in step.Up) if (Of(PcKeys.Of(id), false) is { } one) all.Add(one);
        if (step.X != 0 || step.Y != 0) all.Add(new() { X = step.X, Y = step.Y, Flags = Pushed });
        if (step.Wheel != 0) all.Add(new() { Data = step.Wheel * 120, Flags = Wheel });
        foreach (var id in step.Down) if (Of(PcKeys.Of(id), true) is { } one) all.Add(one);
        if (all.Count > 0) device.Send([.. all]);
    }

    // By its place on the keyboard: that is what games ask for, and it is the same on a German one.
    private static Input? Of(PcKey? key, bool down) => key switch
    {
        { Mouse: >= 1 and <= 3 } => new() { Flags = (down ? 2u : 4u) << 2 * (key.Mouse - 1) }, // Left 2 and 4, right 8 and 16, middle 32 and 64.
        { Scan: > 0 } => new() { Type = 1, Scan = key.Scan, KeyFlags = ByScan | (key.Extended ? Extended : 0) | (down ? 0 : Up) },
        _ => null
    };

    private void Run()
    {
        long last = Stopwatch.GetTimestamp();
        bool fine = false;
        try
        {
            while (!stop.Wait(Volatile.Read(ref keys) == null ? 50 : 4))
            {
                // Windows wakes a thread only every 15 ms unless somebody asks for more. Only while a game needs it.
                if (Volatile.Read(ref keys) != null != fine) Fine(fine = !fine);
                long now = Stopwatch.GetTimestamp();
                Step(Environment.TickCount64, (now - last) / (double)Stopwatch.Frequency);
                last = now;
            }
        }
        // An error here would end Sofaro at once, with everything still pressed.
        catch (Exception error) { Trace.TraceError($"The controller sends no keys any more: {error}"); }
        try
        {
            Use(null);
            if (fine) Fine(false);
        }
        catch (Exception error) { Trace.TraceError($"Letting go of the keys: {error}"); }
        // Nobody waits for this. It ends with Sofaro at the latest.
        for (long end = Environment.TickCount64 + OwedFor; Owes && Environment.TickCount64 < end; Thread.Sleep(20)) Step(Environment.TickCount64, 0);
    }

    // Behind a game that covers everything Windows 11 does not keep to the milliseconds any more, unless a program says that it needs them.
    private static void Fine(bool on)
    {
        const int powerThrottling = 4;
        const uint ignoreTimer = 4;
        _ = on ? timeBeginPeriod(1) : timeEndPeriod(1);
        var state = new Throttling { Version = 1, Control = on ? ignoreTimer : 0 };
        _ = SetProcessInformation(GetCurrentProcess(), powerThrottling, ref state, Marshal.SizeOf<Throttling>()); // Windows 10 does not know it and does not need it.
    }

    public void Dispose()
    {
        Use(null);
        stop.Set();
        thread?.Join(500);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Throttling { public uint Version, Control, State; }
    [DllImport("kernel32")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32")] private static extern bool SetProcessInformation(nint process, int what, ref Throttling value, int size);

    [DllImport("winmm")] private static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm")] private static extern uint timeEndPeriod(uint milliseconds);

    /// <summary>Windows drops made-up keys without a word when the program has more rights than Sofaro. True also when nobody can say.</summary>
    public static bool Refuses(ProcessKey game)
    {
        if (Raised(Environment.ProcessId) == true) return false;
        return Raised(game.Pid) != false;
    }

    private static bool? Raised(int pid)
    {
        const uint limited = 0x1000, query = 8;
        const int elevation = 20;
        var process = OpenProcess(limited, false, pid);
        if (process == 0) return null;
        try
        {
            if (!OpenProcessToken(process, query, out var token)) return null;
            try { return GetTokenInformation(token, elevation, out int raised, 4, out _) ? raised != 0 : null; }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    [DllImport("kernel32")] private static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("advapi32")] private static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32")] private static extern bool GetTokenInformation(nint token, int what, out int value, int size, out int needed);

    private sealed class Device : IKeyDevice
    {
        private const int Places = 4;
        private const long LookAgain = 3000; // Asking for a controller that is not there takes Windows long.
        private readonly long[] next = new long[Places];
        private readonly PadState?[] all = new PadState?[Places];
        private int used = -1;

        public nint Front() => GetForegroundWindow();

        public bool Takes(nint window) => window != 0 && GetWindowThreadProcessId(window, out int pid) != 0 && (pid == Environment.ProcessId || Raised(Environment.ProcessId) == true || Raised(pid) == false);

        // One of them. Two people do not play one game with one keyboard.
        public PadState? Read(long now)
        {
            for (int place = 0; place < Places; place++)
            {
                if (now < next[place]) continue;
                all[place] = Ask(place);
                if (all[place] == null) next[place] = now + LookAgain;
            }
            return (used = Choose(used, all)) < 0 ? null : all[used];
        }

        // XInput: up, down, left, right, Menu, View, left stick, right stick, LB, RB, two unused, A, B, X, Y.
        private static readonly PadPart?[] Parts = [PadPart.Up, PadPart.Down, PadPart.Left, PadPart.Right, PadPart.Menu, PadPart.View, PadPart.LeftStick, PadPart.RightStick, PadPart.LeftBumper, PadPart.RightBumper, null, null, PadPart.A, PadPart.B, PadPart.X, PadPart.Y];

        private static PadState? Ask(int place)
        {
            if (XInputGetState(place, out var state) != 0) return null;
            uint buttons = 0;
            for (int i = 0; i < Parts.Length; i++) if ((state.Buttons >> i & 1) != 0 && Parts[i] is { } part) buttons |= PadState.Bit(part);
            // Up is positive there and negative here.
            return new(state.LeftX / 32768.0, -state.LeftY / 32768.0, state.RightX / 32768.0, -state.RightY / 32768.0, state.LeftTrigger / 255.0, state.RightTrigger / 255.0, buttons);
        }

        public bool? PointerShown()
        {
            var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
            return GetCursorInfo(ref info) ? (info.Flags & 1) != 0 : null;
        }

        public bool IsDown(PcKey key)
        {
            const uint scanToKey = 3;
            // The buttons as they are sent: with swapped ones a click is made with the right one.
            bool swapped = GetSystemMetrics(23) != 0;
            uint code = key.Mouse switch { 1 => swapped ? 2u : 1, 2 => swapped ? 1u : 2, 3 => 4, _ => MapVirtualKeyW(key.Scan | (key.Extended ? 0xE000u : 0), scanToKey) };
            return code != 0 && (GetAsyncKeyState((int)code) & 0x8000) != 0;
        }

        // Who has swapped the two buttons in Windows gets a click with the right one.
        public void Send(Input[] all)
        {
            if (GetSystemMetrics(23) != 0)
                all = [.. all.Select(one => one.Type != 0 ? one : one with { Flags = one.Flags switch { 2 => 8, 4 => 16, 8 => 2, 16 => 4, var other => other } })];
            _ = SendInput((uint)all.Length, all, Marshal.SizeOf<Input>());
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct State
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo { public int Size, Flags; public nint Cursor; public int X, Y; }

        [DllImport("xinput1_4")] private static extern int XInputGetState(int place, out State state);
        [DllImport("user32")] private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32")] private static extern nint GetForegroundWindow();
        [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
        [DllImport("user32")] private static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32")] private static extern uint MapVirtualKeyW(uint code, uint kind);
        [DllImport("user32")] private static extern int GetSystemMetrics(int what);
    }
}
