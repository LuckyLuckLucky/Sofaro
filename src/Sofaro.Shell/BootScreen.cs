using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Boot;

namespace Sofaro.Shell;

// Shows the start screen over everything and takes itself away afterwards.
internal sealed class BootScreen
{
    private const string Bus = "Start screen"; // Of its own: the loudness of a player that plays must not be changed (Godot issue 124217).
    private readonly BootShow show;
    private readonly Look.Fonts fonts;
    private readonly Control all = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Control name = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly VideoStreamPlayer? video;
    private readonly AudioStreamPlayer? sound;
    private readonly float loud;
    private static BootScreen? ringing; // Its last note is still heard over home.

    // Still: without motion. Loudness: that of the small sounds, null for none. Silent: for a test, everything happens and the bus is mute.
    internal BootScreen(Control parent, Look.Fonts fonts, Intro intro, bool still, float? loudness, bool silent = false)
    {
        ringing?.Quiet(); // Watched again at once: two of them would share one bus.
        this.fonts = fonts;
        parent.AddChild(all);
        all.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var dark = new ColorRect { Color = Look.Black, MouseFilter = Control.MouseFilterEnum.Ignore };
        Fill(dark);
        var found = still ? null : BootVideo.Find(intro);
        show = new(found?.Length);
        if (found is not { } files)
        {
            name.Draw += Draw;
            Fill(name);
            return;
        }
        // As large as fits. Around it lies the black of the video itself.
        video = new() { Stream = new VideoStreamTheora { File = files.Video }, Expand = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        var frame = new AspectRatioContainer { Ratio = Look.BootShape, StretchMode = AspectRatioContainer.StretchModeEnum.Cover, ClipContents = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        frame.AddChild(video);
        Fill(frame);
        video.Play();
        if (loudness is not { } level || files.Sound == null || AudioStreamOggVorbis.LoadFromFile(files.Sound) is not { } stream) return;
        loud = level;
        AudioServer.AddBus();
        AudioServer.SetBusName(AudioServer.BusCount - 1, Bus);
        AudioServer.SetBusMute(AudioServer.BusCount - 1, silent);
        sound = new() { Stream = stream, Bus = Bus };
        Volume(1);
        all.AddChild(sound);
        sound.Play();
    }

    private void Fill(Control part)
    {
        all.AddChild(part);
        part.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
    }

    internal bool Open => show.Open;
    internal string Trace => "Boot";

    // Free: nothing else needs the screen. Once per frame, false after the last one.
    internal bool Tick(double delta, bool free)
    {
        if (free) show.Tick(delta, video?.StreamPosition ?? 0);
        else show.End();
        if (!show.Open)
        {
            Leave();
            return false;
        }
        all.Modulate = Look.Faded(Look.White, (float)show.Frame.Cover);
        if (pressed) Volume((float)show.Frame.Cover);
        name.QueueRedraw();
        return true;
    }

    private bool pressed, ended;

    internal bool Press(Commands command)
    {
        pressed = true;
        return show.Press(command.Direction != 0 || command.Change != 0);
    }

    // At the end of the video its last note may ring on over home. After a press nothing does.
    private void Leave()
    {
        video?.Stop();
        if (sound is { Playing: true } && !pressed)
        {
            ringing = this;
            sound.Reparent(all.GetParent());
            sound.Finished += Quiet;
        }
        else if (sound != null) Quiet();
        all.QueueFree();
    }

    private void Quiet()
    {
        if (ended) return;
        ended = true;
        if (ringing == this) ringing = null;
        sound!.Stop();
        sound.QueueFree();
        if (AudioServer.GetBusIndex(Bus) is > 0 and var bus) AudioServer.RemoveBus(bus);
    }

    private void Volume(float part)
    {
        if (sound != null && AudioServer.GetBusIndex(Bus) is > 0 and var bus) AudioServer.SetBusVolumeDb(bus, loud + Mathf.LinearToDb(Math.Max(.001f, part)));
    }

    private void Draw()
    {
        float width = Look.BootLogo * Logo.Width / Logo.Height;
        name.DrawTextureRect(Logo.Texture, new((name.Size.X - width) / 2, (name.Size.Y - Look.BootLogo) / 2, width, Look.BootLogo), false, Look.Faded(Look.White, (float)show.Frame.Name));
    }
}
