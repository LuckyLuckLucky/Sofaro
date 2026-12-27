using Godot;
using System.Globalization;
using Sofaro.Core;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// Which renderer this Sofaro has, how it hands over to another one, and how it tells its watcher that all is well.
// Godot has to know its renderer before any code of Sofaro runs. So Sofaro always starts with OpenGL, and the choice
// reaches Godot only on the command line of a second start. A renderer that fails can never stand in the way of the next start.
// The decisions are in Core/Renderer.cs, where they have tests.
internal sealed class RendererRun
{
    private const int LookMs = 5_000, FirstLookMs = 10_000, StuckMs = 3_000;
    private readonly string exe = OS.GetExecutablePath(), folder, test;
    private readonly string[] all;
    private readonly bool isFixed;
    private readonly RendererFile file;
    private readonly long start = System.Environment.TickCount64;
    private readonly FrontWish? front;
    private string card = "";
    // Only in a Sofaro that is watched.
    private RendererMark? mark;
    private RendererSignals? signals;
    private IDisposable? watcher; // The second one, if the first is gone.
    private bool good, kept, written, answered, stalled;
    private int hidden;
    private long looked, goodAt;
    private Task writing = Task.CompletedTask, looking = Task.CompletedTask;
    private RendererLeave? leave;

    internal RendererChoice InUse { get; } = Renderers.Of(RenderingServer.GetCurrentRenderingDriverName());
    // It has handed over, or another Sofaro is just starting. Nothing else may be opened any more.
    internal bool Leaves { get; private set; }
    // One sentence for home, until the player starts a game or opens the settings.
    internal string? Note { get; set; }
    // "Keep this picture?" is due.
    internal bool Asks => mark is { Ask: true } && good && !answered && leave == null;
    // The player wants another renderer. Main ends Sofaro then.
    internal bool LeavesNow(bool released) => leave?.Now(System.Environment.TickCount64, released) == true;
    internal bool ToFront(bool focused, bool browsing) => front?.Now(System.Environment.TickCount64, focused, browsing) == true;

    // Godot does not clear a program away like OpenGL's: on some PCs the next Vulkan start hangs after one that was cut off.
    // So with these two Sofaro goes down the long way.
    internal bool Modern => InUse != RendererChoice.OpenGL;

    internal static string[] User => OS.GetCmdlineUserArgs();

    // True: this process was a watcher and is done.
    internal static bool Watched()
    {
        if (!OperatingSystem.IsWindows() || RendererArguments.Value(User, "watch") is not { } order) return false;
        try
        {
            new OwnMemory().Release();
            RendererWatcher.Run(order, line => GD.Print($"{DateTime.Now:HH:mm:ss.fff} {line}"));
        }
        catch (Exception error) { GD.PushError($"Watcher: {error}"); }
        return true;
    }

    internal RendererRun(string folder, Settings settings, bool probe)
    {
        this.folder = folder;
        var own = User;
        test = probe ? RendererArguments.Value(own, "test") ?? "" : "";
        all = [.. System.Environment.GetCommandLineArgs().Skip(1)];
        file = new(folder);
        if (!OperatingSystem.IsWindows()) return;
        mark = RendererMark.Of(RendererArguments.Value(own, "watched"));
        isFixed = mark == null && RendererArguments.Given(all);
        // Whatever goes wrong here, Sofaro opens with the renderer it has.
        try
        {
            bool wanted = RendererWatcher.WaitFor(RendererArguments.Value(own, "after")) | RendererArguments.Failure(own) is { Front: true } | mark is { Front: true };
            front = new(System.Environment.TickCount64, wanted);
            if (mark != null) Begin(mark);
            else Choose(settings, own);
        }
        catch (Exception error) { GD.PushError($"Renderer: {error}"); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void Begin(RendererMark mine)
    {
        signals = new(mine.Run);
        signals.SayBusy(true); // Until the first frame is over. The library may lie on a drive that sleeps.
        card = GraphicsCard.Names();
        if (test == "Early") System.Environment.Exit(1);
        // Godot takes another one by itself when a driver says no.
        if (InUse != mine.Choice && test == "")
        {
            mark = mine with { Ask = false };
            written = true;
            file.Set(mine.Choice, new(RendererStatus.Failed, RendererReason.NotAvailable, card, DateTimeOffset.UtcNow));
        }
        Tell();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void Choose(Settings settings, string[] own)
    {
        var tried = RendererArguments.Choice(RendererArguments.Value(own, "try"));
        var failure = RendererArguments.Failure(own);
        // Without another renderer, now or before, there is nothing to read, to ask or to start.
        if (tried == null && failure == null && Renderers.Engine(settings.Renderer) == RendererChoice.OpenGL && file.All.Count == 0) return;
        card = GraphicsCard.Names();
        // The watcher has written it already. This is for a disk that was busy in that moment.
        if (failure is { } fell && file[fell.Choice]?.Status != RendererStatus.Failed) file.Set(fell.Choice, new(RendererStatus.Failed, fell.Reason, card, DateTimeOffset.UtcNow));
        var plan = RendererPlan.For(settings.Renderer, tried, isFixed || failure != null, file.All, file.Unreadable, card, DateTimeOffset.UtcNow, RendererWatcher.Runs);
        if (plan.Twice)
        {
            Leaves = true;
            return;
        }
        if (plan.Failed is { } found) file.Set(found.Choice, new(RendererStatus.Failed, found.Reason, card, DateTimeOffset.UtcNow));
        if (plan.Start is { } other)
        {
            RendererMark next = new(Guid.NewGuid().ToString("N"), other, plan.Ask, plan.Known, RendererWatcher.InFront(System.Environment.ProcessId));
            // A test never lets the graphics driver see a program that is cut off: the stand-in draws with OpenGL.
            Leaves = RendererWatcher.HandOver(exe, RendererArguments.Watched(all, next, test), Watcher, RendererArguments.Restart(all), next, card, folder, file, GD.PushError);
            if (Leaves) return;
            Note = Renderers.OnHome(other, RendererReason.Unwatched, InUse);
        }
        Tell();
    }

    // The first Sofaro after a failure says so on home. Later the settings still know it.
    private void Tell()
    {
        foreach (var (untold, record) in file.All.Where(r => r.Value is { Status: RendererStatus.Failed, Told: false }).ToArray())
        {
            Note ??= Renderers.OnHome(untold, record.Reason, InUse);
            file.Set(untold, record with { Told = true });
        }
    }

    private string[] Watcher => RendererArguments.Watcher(all, Path.Combine(folder, "renderer-watch.log"));

    // Around everything Sofaro does in a frame. A drive that wakes up can hold any of it up, and that is not the renderer's fault.
    internal void Busy(bool busy)
    {
        if (OperatingSystem.IsWindows()) signals?.SayBusy(busy);
    }

    // Once per frame. Hidden: nothing is drawn on purpose, because a game runs in front. Playing: a game starts or runs.
    internal void Frame(bool hides, bool playing)
    {
        if (signals == null || mark == null || !OperatingSystem.IsWindows()) return;
        signals.SayGame(playing);
        long now = System.Environment.TickCount64;
        if (good && now - goodAt > StuckMs) Fail();
        if (hides || DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Minimized) hidden++;
        if (!good && test != "NoPicture" && RendererGood.Enough(Engine.GetFramesDrawn(), hidden))
        {
            (good, goodAt) = (true, now);
            signals.SayGood();
            // A picture that is asked about counts once the player keeps it.
            if (!mark.Ask) Keep();
        }
        if (now - looked < LookMs || now - start < FirstLookMs || !looking.IsCompleted) return;
        looked = now;
        var (mine, says) = (mark, signals);
        looking = Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows() || RendererSignals.HasWatcher(mine.Run) || RendererWatcher.Lives(watcher)) return;
            GD.PushWarning("The watcher is gone, a new one starts.");
            watcher?.Dispose();
            watcher = null;
            try { watcher = RendererWatcher.WatchMe(exe, Watcher, RendererArguments.Restart(all), says, mine.Choice, mine.Known, mine.Run, card, folder); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { GD.PushError($"No watcher: {error.Message}"); }
        });
    }

    // What a test can order. Hang: outside of Sofaro's own part of the frame, like a graphics driver. Slow: inside, like a drive that wakes up.
    private void Fail()
    {
        if (test == "Hang") Callable.From(() => Thread.Sleep(Timeout.Infinite)).CallDeferred();
        // Above the first 64 KB, so .NET does not take it for an empty reference.
        if (test == "Crash") System.Runtime.InteropServices.Marshal.WriteByte(unchecked((nint)0x7FFF_0000_0000), 0);
        if (test != "Slow" || stalled) return;
        stalled = true;
        Thread.Sleep(20_000);
    }

    // The game list cannot be opened, and Main draws only that message. It is not the renderer's fault.
    internal void Trouble()
    {
        if (OperatingSystem.IsWindows()) signals?.SayGood();
    }

    // The disk may take its time, the next picture does not wait for it.
    private void Keep()
    {
        kept = true;
        if (!written) writing = Task.Run(Write);
    }

    private void Write() => written = file.Set(mark!.Choice, new(RendererStatus.Good, Card: card, At: DateTimeOffset.UtcNow));

    internal KeepPicture Question(RendererChoice saved) => new(mark!.Choice, RendererPlan.Back(saved, mark.Choice, file.All), System.Environment.TickCount64);

    // The answer to "Keep this picture?". Pressed: a button said no, so home does not have to tell it once more.
    internal void Answer(bool keep, bool pressed, SettingsStore store)
    {
        answered = true;
        if (keep)
        {
            // First the choice, then the record: if the PC dies in between, the next start takes OpenGL.
            store.Change(store.Current with { Renderer = mark!.Choice });
            store.Flush();
            Keep();
            return;
        }
        file.Set(mark!.Choice, new(RendererStatus.Failed, RendererReason.NotKept, card, DateTimeOffset.UtcNow, Told: pressed));
        leave = new(RendererArguments.Restart(all), System.Environment.TickCount64);
    }

    // From the settings, after "Restart Sofaro now?".
    private void Restart(RendererChoice wanted) => leave = new(RendererArguments.Restart(all, wanted), System.Environment.TickCount64);

    internal RendererRow Row() => new(InUse, engine => file[engine] is { Status: RendererStatus.Failed } record
        ? $"{Renderers.What(engine, record.Reason)} ({record.At.LocalDateTime.ToString("d MMMM", CultureInfo.InvariantCulture)})" : null, isFixed, Restart);

    // The first step of closing. From here on the watcher starts nothing again.
    internal void Closing()
    {
        if (signals == null || mark == null || !OperatingSystem.IsWindows()) return;
        signals.SayBusy(true);
        signals.SayClosing();
        writing.Wait(2_000);
        if (writing.IsCompleted && RendererGood.AtTheEnd(mark, good, answered, kept, written, card, DateTimeOffset.UtcNow) is (true, var record)) file.Set(mark.Choice, record);
    }

    // The last step, when the library is closed and saved. What is left belongs to Godot and the graphics driver.
    internal void StartNext()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { if (leave != null) RendererWatcher.StartNext(exe, leave.Next); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or ArgumentException) { GD.PushError($"Sofaro could not start again: {error.Message}"); }
        signals?.SayBusy(false);
    }
}
