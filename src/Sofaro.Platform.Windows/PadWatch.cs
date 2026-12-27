using System.Runtime.InteropServices;

namespace Sofaro.Platform.Windows;

/// <summary>Catches a press that begins and ends inside one long picture. Godot asks an Xbox controller only once per picture.</summary>
// Only what went down is remembered. What is still held Godot sees by itself, so no press counts twice.
public sealed class PadWatch : IDisposable
{
    // Reads one place: null when no controller is there. The bits are those of XInput.
    internal delegate ushort? Reader(int place);

    private const int Places = 4;
    // Well below the shortest press of a person (about 30 ms).
    private static readonly TimeSpan Each = TimeSpan.FromMilliseconds(4), Idle = TimeSpan.FromMilliseconds(30);
    // Asking for a controller that is not there takes Windows long.
    private const long LookAgain = 3000;
    // A press that waited this long for the focus means nothing any more.
    private const long Longest = 2000;

    private readonly Reader read;
    private readonly Func<bool> front;
    private readonly ushort?[] last = new ushort?[Places];
    private readonly long[] next = new long[Places];
    private readonly ManualResetEventSlim stop = new();
    private volatile bool listens = true;
    private bool here; // At the last step.
    private int pressed;
    private long latest, wentDown; // The last step, and the last press.

    // Front: whether the window of Sofaro is in front right now.
    public PadWatch(Func<bool> front) : this(Ask, front) => new Thread(Run) { IsBackground = true, Name = "Controller" }.Start();
    internal PadWatch(Reader read, Func<bool> front) => (this.read, this.front) = (read, front);

    /// <summary>What went down since the last call, one bit for each button as Godot numbers them. Listens says whether Sofaro has
    /// the buttons. Without them only a press while its window is in front is kept, and otherwise the watch rests.</summary>
    public uint Take(bool listens)
    {
        bool waited = !this.listens;
        this.listens = listens;
        // Godot tells about the focus one picture late. What was pressed in front of Sofaro waits for that.
        if (!listens && front()) return 0;
        var bits = (ushort)Interlocked.Exchange(ref pressed, 0);
        return listens && !(waited && Volatile.Read(ref latest) - Volatile.Read(ref wentDown) > Longest) ? Numbered(bits) : 0;
    }

    /// <summary>Nothing that was pressed so far counts.</summary>
    public void Forget() => Interlocked.Exchange(ref pressed, 0);

    internal void Step(long now)
    {
        // By the window and not only by the last picture: that one can be long, and Sofaro has come to the front inside of it.
        Volatile.Write(ref latest, now);
        bool before = here;
        here = listens || front();
        if (!here)
        {
            Interlocked.Exchange(ref pressed, 0);
            return;
        }
        // What is held at the first look was pressed for somebody else.
        if (!before)
        {
            Array.Clear(last);
            Array.Clear(next);
        }
        for (int place = 0; place < Places; place++)
        {
            if (now < next[place]) continue;
            var known = last[place];
            var bits = last[place] = read(place);
            if (bits == null) next[place] = now + LookAgain;
            // The first look at a controller says only what was held before.
            else if (known is { } old && (bits.Value & ~old) is not 0 and var down)
            {
                Volatile.Write(ref wentDown, now);
                Interlocked.Or(ref pressed, down);
            }
        }
    }

    private void Run()
    {
        try { while (!stop.Wait(listens || here ? Each : Idle)) Step(Environment.TickCount64); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or ObjectDisposedException) { }
    }

    // XInput: up, down, left, right, Menu, View, left stick, right stick, LB, RB, two unused, A, B, X, Y.
    private static ReadOnlySpan<sbyte> Numbers => [11, 12, 13, 14, 6, 4, 7, 8, 9, 10, -1, -1, 0, 1, 2, 3];

    internal static uint Numbered(ushort bits)
    {
        uint all = 0;
        for (int i = 0; i < 16; i++)
            if ((bits >> i & 1) != 0 && Numbers[i] >= 0) all |= 1u << Numbers[i];
        return all;
    }

    /// <summary>View and Menu are held right now: the player asks for a safe start. Windows can take long to answer, so on a worker.</summary>
    public static bool AsksForSafeStart()
    {
        try { return Safe(Ask); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private const ushort MenuAndView = 0x30;
    internal static bool Safe(Reader read) => Enumerable.Range(0, Places).Any(place => read(place) is { } bits && (bits & MenuAndView) == MenuAndView);

    public void Dispose() => stop.Set();

    private static ushort? Ask(int place) => XInputGetState(place, out var state) == 0 ? state.Buttons : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }

    [DllImport("xinput1_4")] private static extern int XInputGetState(int place, out State state);
}
