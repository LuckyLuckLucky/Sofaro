using Godot;
using Sofaro.Core;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// The batteries of the controllers and the pointer of the mouse. Both only while Sofaro is what the player sees.
internal sealed class PadCare
{
    private const int Each = 60_000, Soon = 3_000; // A controller that has just come does not know its battery yet.
    internal readonly PadBatteries Batteries = new();
    private readonly PointerRule pointer = new();
    private Task<PadPower[]>? looking;
    private long next;
    private bool changed; // A controller came or went during the look, so its answer can belong to another one.

    internal void Connection(int device)
    {
        Batteries.Gone(device);
        (changed, next) = (true, System.Environment.TickCount64 + Soon);
    }

    internal void Input(InputEvent input, bool press)
    {
        if (input is InputEventMouseMotion mouse) pointer.Mouse(mouse.Relative.Length(), System.Environment.TickCount64);
        else if (press) pointer.Press();
    }

    // Visible: no game is in front. Quiet: also none runs behind Sofaro, so the pointer is ours.
    internal void Tick(bool visible, bool quiet)
    {
        long now = System.Environment.TickCount64;
        pointer.Tick(visible && quiet, now);
        var mode = pointer.Hidden ? Godot.Input.MouseModeEnum.Hidden : Godot.Input.MouseModeEnum.Visible;
        if (Godot.Input.MouseMode != mode) Godot.Input.MouseMode = mode;

        if (looking is { IsCompleted: true })
        {
            if (looking.IsCompletedSuccessfully && !changed) Batteries.Read(looking.Result);
            looking = null;
        }
        if (looking != null || !visible || now < next || !OperatingSystem.IsWindows()) return;
        (next, changed) = (now + Each, false);
        var pads = Godot.Input.GetConnectedJoypads().Select(id =>
        {
            using var info = Godot.Input.GetJoyInfo(id);
            return (Id: id, Place: info.TryGetValue("xinput_index", out var place) ? place.AsInt32() : -1);
        }).ToArray();
        looking = Task.Run(() => pads.Select(pad => new PadPower(pad.Id, pad.Place < 0 || !OperatingSystem.IsWindows() ? null : PadBattery.Read(pad.Place))).ToArray());
    }
}
