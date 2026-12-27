using Godot;

namespace Sofaro.Shell;

// Only with --display-probe: a thin frame around the whole picture. ScreenRun looks for it on the real screen
// and sees by it whether the picture reaches every side.
internal sealed partial class ProbeFrame : CanvasLayer
{
    private readonly Control frame = new() { MouseFilter = Control.MouseFilterEnum.Ignore };

    internal ProbeFrame()
    {
        Layer = 100;
        AddChild(frame);
        frame.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        frame.Draw += () => frame.DrawRect(new Rect2(Vector2.Zero, frame.Size).Grow(-2), Look.ProbeMark, false, 4);
    }
}
