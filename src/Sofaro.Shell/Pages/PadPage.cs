using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// "Test the controller". It lies over the settings. No button does anything here except being shown, see PadTest.
internal sealed class PadPage(Desk desk, PadScreen paint, PadBatteries batteries, string? trial = null) : IScreen
{
    private PadTest? test;
    private PadNow[] pads = [];

    internal bool IsOpen => test != null;
    public string Trace => $"Settings,Pads/{string.Join('+', pads.Select(pad => pad.Buttons.ToString("x")))}";
    private static readonly (HintKey, string)[] Hold = [(HintKey.Back, "Hold to go back")], AtOnce = [(HintKey.Back, "Back")];
    public (HintKey Key, string Label)[]? Hints => desk.Hints.Current == Hint.Keyboard ? AtOnce : Hold; // Escape needs no holding.
    public bool Covers => true;

    internal void Enter()
    {
        (test, pads) = (new(), []);
        desk.Layer = this;
        desk.Release();
    }

    public void Close() => test = null;
    public bool Input(Commands command, long at) => true;

    public void Read(Buttons held, long at)
    {
        if (test == null) return;
        pads = int.TryParse(trial, out int count) ? [.. Enumerable.Range(0, count).Select(MadeUp)] : [.. Godot.Input.GetConnectedJoypads().Order().Select(Now)];
        var back = desk.Settings.SwapConfirm ? JoyButton.A : JoyButton.B;
        if (!test.Tick(System.Environment.TickCount64, desk.Usable, pads, (int)back, Godot.Input.IsKeyPressed(Key.Escape))) return;
        desk.Lift();
        desk.Release();
        desk.Felt(Feel.Back);
    }

    internal void Draw() => paint.Show(test == null ? null : new(pads, [.. pads.Select(pad => batteries.Of(pad.Id))], [.. pads.Select(Symbols)],
        test.Held, test.Alone));

    // What is printed on this one, whatever the settings say about the hints.
    private Hint Symbols(PadNow pad)
    {
        if (trial != null) return pad.Id % 3 == 0 ? Hint.Xbox : pad.Id % 3 == 1 ? Hint.PlayStation : Hint.Neutral;
        using var info = Godot.Input.GetJoyInfo(pad.Id);
        var hints = new Hints();
        hints.Use(info.TryGetValue("vendor_id", out var vendor) ? vendor.AsInt32() : 0, info.ContainsKey("xinput_index"));
        return hints.Current;
    }

    // Only for pictures in a test run: controllers that are not there, each with something pressed.
    private static PadNow MadeUp(int id) => new(id, id == 1 ? "PlayStation controller with a name that is far too long for its card" : $"Controller {id + 1}",
        (uint)(1 << id | 1 << (int)JoyButton.DpadLeft | (id == 0 ? 1 << (int)JoyButton.LeftShoulder | 1 << (int)JoyButton.Start | 1 << (int)JoyButton.RightStick : 0)), -.62f, .35f, .08f, -.02f, .7f, id * .3f);

    private static PadNow Now(int id)
    {
        uint buttons = 0;
        for (var button = JoyButton.A; button < JoyButton.SdlMax; button++)
            if (Godot.Input.IsJoyButtonPressed(id, button)) buttons |= 1u << (int)button;
        float Axis(JoyAxis axis) => Godot.Input.GetJoyAxis(id, axis);
        return new(id, Godot.Input.GetJoyName(id).ReplaceLineEndings(" "), buttons, Axis(JoyAxis.LeftX), Axis(JoyAxis.LeftY), Axis(JoyAxis.RightX), Axis(JoyAxis.RightY),
            Axis(JoyAxis.TriggerLeft), Axis(JoyAxis.TriggerRight));
    }
}
