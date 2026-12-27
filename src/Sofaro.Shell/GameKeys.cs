using System.Runtime.Versioning;
using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Guards;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// While a game runs that knows only keyboard and mouse, the controller sends it keys. Only where the player has chosen a kind for that game,
// and never into one that has or may have a guard against cheating: that is asked again at every start, not only when the row is shown, and for the programs that really run.
// Itself: what the tracker knows to be the game.
[SupportedOSPlatform("windows")]
internal sealed class GameKeys(Desk desk, Func<ProcessKey[]> itself) : IDisposable
{
    private sealed record Found(PadSetup? Setup, IReadOnlyDictionary<string, string>? Set, string? Problem, ProcessKey[] To);

    private KeySender? sender; // Its thread lives only while it is needed.
    private (string Game, string? Line, ProcessKey[] Live, ProcessKey[] Itself)? now;
    private ProcessKey[] to = []; // Only the windows of these.
    private Task<Found>? looking;

    /// <summary>Why the keys the player has asked for do not come. Null while all is well.</summary>
    public string? Problem { get; private set; }
    public PadSetup? Sends { get; private set; }

    // Once a picture. Front: the window of the game while it is in front, otherwise 0.
    public void Tick(nint front)
    {
        var running = desk.App == null ? desk.Flow.LiveGame : null;
        if (running == null || desk.Flow.Live is not { Length: > 0 } live)
        {
            if (now != null) End();
            return;
        }
        var id = desk.Games.View.Resolve(running.Id);
        var line = desk.Games.View.Library.Options.FirstOrDefault(option => option.GameId == id && option.Name == PadSetup.Option)?.Value;
        // A launcher can become the game a moment later, and Minecraft tells its folder only by its own program.
        var sure = itself();
        if (now is not { } old || old.Game != id || old.Line != line || !old.Live.SequenceEqual(live) || !old.Itself.SequenceEqual(sure))
        {
            Stop();
            now = (id, line, live, sure);
            if (line != null) looking = Task.Run(() => Look(running, id, line, live, sure));
        }
        if (looking is { IsCompleted: true } done)
        {
            looking = null;
            var found = done.IsCompletedSuccessfully ? done.Result : new(null, null, NotLooked, []);
            (Sends, Problem, to) = (found.Setup, found.Problem, found.To);
            if (found.Setup != null) (sender ??= new()).Use(found.Setup, found.Set);
        }
        if (Sends == null) return;
        sender!.Feed(Pad());
        // A program that the game has opened gets nothing, an editor for example.
        sender.Allow(front != 0 && GameWindow.IsOf(front, to) ? front : 0);
    }

    private static string NotLooked => Say.It("The controller sends no keys: Sofaro could not look at this game");

    private Found Look(Game running, string id, string line, ProcessKey[] live, ProcessKey[] sure)
    {
        static Found No(string? why) => new(null, null, why, []);
        if (PadSetup.Read(line) is not { } setup) return No(null);
        if (!desk.Games.MayGetKeys(id)) return No(Guarded);
        var verdict = KeyGuard.Judge(setup.Kind == "minecraft", running, [.. live.Select(key => KeyGuard.Look(key, sure.Contains(key)))]);
        if (verdict.Answer != KeyAnswer.Yes)
            return No(verdict.Answer switch
            {
                KeyAnswer.NotYet => Say.It("The controller sends no keys yet: the game itself is not there"),
                KeyAnswer.Guard => Guarded,
                KeyAnswer.Rights => Say.It("The controller sends no keys: this game runs with administrator rights"),
                KeyAnswer.Mod => Say.It("The controller sends no keys: a mod of this Minecraft does it, or it is made for races"),
                _ => NotLooked
            });
        if (setup.Kind != "minecraft" || verdict.Minecraft is not { } folder) return new(setup, null, null, verdict.To);
        // Its keys can have been changed. Without the file they are those of a new game.
        try
        {
            var file = Path.Combine(folder, "options.txt");
            return new(setup, File.Exists(file) ? MinecraftKeys.Read(File.ReadLines(file)) : null, null, verdict.To);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(setup, null, null, verdict.To); }
    }

    private static string Guarded => Say.It("The controller sends no keys: this game may have a guard against cheating");

    // Xbox controllers are read by the sender itself, faster than a picture. This is for all others.
    // Several can be there: the one that is used counts, as in the sender.
    private long usedPad = -1;
    private PadState? Pad()
    {
        List<long> ids = [];
        List<PadState?> all = [];
        foreach (var id in Input.GetConnectedJoypads())
        {
            using var info = Input.GetJoyInfo(id);
            if (info.ContainsKey("xinput_index")) continue;
            uint buttons = 0;
            foreach (var (button, part) in Parts) if (Input.IsJoyButtonPressed(id, button)) buttons |= PadState.Bit(part);
            double Axis(JoyAxis axis) => Input.GetJoyAxis(id, axis);
            ids.Add(id);
            all.Add(new PadState(Axis(JoyAxis.LeftX), Axis(JoyAxis.LeftY), Axis(JoyAxis.RightX), Axis(JoyAxis.RightY), Axis(JoyAxis.TriggerLeft), Axis(JoyAxis.TriggerRight), buttons));
        }
        int one = KeySender.Choose(ids.IndexOf(usedPad), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(all));
        usedPad = one < 0 ? -1 : ids[one];
        return one < 0 ? null : all[one];
    }

    private static readonly (JoyButton, PadPart)[] Parts =
    [
        (JoyButton.A, PadPart.A), (JoyButton.B, PadPart.B), (JoyButton.X, PadPart.X), (JoyButton.Y, PadPart.Y), (JoyButton.LeftShoulder, PadPart.LeftBumper), (JoyButton.RightShoulder, PadPart.RightBumper),
        (JoyButton.LeftStick, PadPart.LeftStick), (JoyButton.RightStick, PadPart.RightStick), (JoyButton.DpadUp, PadPart.Up), (JoyButton.DpadDown, PadPart.Down), (JoyButton.DpadLeft, PadPart.Left), (JoyButton.DpadRight, PadPart.Right),
        (JoyButton.Back, PadPart.View), (JoyButton.Start, PadPart.Menu)
    ];

    private void Stop()
    {
        if (Sends != null) sender!.Use(null);
        (Sends, Problem, looking, to) = (null, null, null, []);
    }

    private void End()
    {
        Stop();
        now = null;
        sender?.Dispose();
        sender = null;
    }

    public void Dispose() => End();
}
