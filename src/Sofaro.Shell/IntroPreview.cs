using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Boot;

namespace Sofaro.Shell;

// The start animation that is chosen, small and without sound beside its row in the settings and in the setup. It begins anew by itself.
internal sealed class IntroPreview
{
    // Only the light of the room stands where the picture comes.
    internal static readonly StageItem Room = StageItem.Light("", null);
    private readonly Panel frame = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore, ClipChildren = CanvasItem.ClipChildrenMode.AndDraw };
    private readonly Rest<string> rest = new(Look.IntroRestMs);
    private VideoStreamPlayer? video;
    private string playing = Intro.Off.Name();

    internal IntroPreview(Control parent)
    {
        frame.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = Look.Black, CornerRadiusTopLeft = Look.IntroCorner, CornerRadiusTopRight = Look.IntroCorner, CornerRadiusBottomLeft = Look.IntroCorner, CornerRadiusBottomRight = Look.IntroCorner });
        parent.AddChild(frame);
    }

    // Can be called in every frame. Left: where the rows end. Null: another row is chosen, or the page is gone.
    internal void Show(SettingsView? view, float left)
    {
        if (view?.Preview != SettingsPreview.Intro)
        {
            rest.Clear();
            Play(Intro.Off.Name());
            return;
        }
        // Whoever goes quickly through the values does not load each one.
        Play(rest.Of(view.Settings.Intro.Name(), System.Environment.TickCount64));
        if (video == null) return;
        var all = ((Control)frame.GetParent()).Size;
        float width = all.X - left - 2 * Look.IntroGap;
        frame.Size = new(width, width / Look.BootShape);
        frame.Position = new(left + Look.IntroGap, (all.Y - frame.Size.Y) / 2);
    }

    private void Play(string intro)
    {
        if (intro == playing) return;
        playing = intro;
        video?.QueueFree();
        video = null;
        frame.Visible = BootVideo.Find((Intro)Array.IndexOf(Intros.Names, intro)) is { } files && Start(files.Video);
    }

    private bool Start(string file)
    {
        video = new() { Stream = new VideoStreamTheora { File = file }, Expand = true, Loop = true, VolumeDb = -80, MouseFilter = Control.MouseFilterEnum.Ignore };
        frame.AddChild(video);
        video.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        video.Play();
        return true;
    }
}
