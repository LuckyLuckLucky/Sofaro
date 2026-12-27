using Godot;
using Sofaro.Core;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// A trailer of YouTube on the stage. Its player is a window of Windows above ours, so nothing of Sofaro can ever lie on it:
// title, line and hints stand beside it. TrailerStage decides.
internal sealed class WebScreen
{
    private const int LoadingMs = 300;
    private readonly Control canvas = new() { Visible = false };
    private readonly Paint paint;
    private readonly string folder;
    private readonly bool silent;
    private readonly List<Task> closing = [];
    private WebVideo? video;
    private string id = "", title = "";
    private long ready;
    private bool plays, loads, blocked;
    private ClickWatch clicks = new();
    private long last;
    private double drawn;
    private (int X, int Y, int Width, int Height) placed;

    // Every Sofaro has a folder of its own, which goes when it closes. Nobody can see later what was watched.
    internal WebScreen(Control parent, Look.Fonts fonts, string profile, bool silent)
    {
        this.silent = silent;
        folder = Path.Combine(Root(profile), Guid.NewGuid().ToString("N"));
        paint = new(canvas, fonts);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += Place;
    }

    private static string Root(string profile) => Path.Combine(profile, "lookup", "youtube");

    // Of a Sofaro that did not close properly. Only folders with names it gives itself.
    internal static void Clean(string profile)
    {
        foreach (var old in Directory.Exists(Root(profile)) ? Directory.GetDirectories(Root(profile)) : [])
            try { if (Guid.TryParseExact(Path.GetFileName(old), "N", out _)) Directory.Delete(old, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal bool Free
    {
        get
        {
            closing.RemoveAll(one => one.IsCompleted);
            return video == null && closing.Count == 0;
        }
    }

    // Refused: this video will not play tomorrow either. Unsure: it can also be that YouTube refuses all of them right now.
    internal bool Refused { get; private set; }
    internal bool Unsure { get; private set; }
    internal string Video => id; // The one on the page. The details can know another one by now.
    internal bool Shown => OperatingSystem.IsWindows() && video?.Page.Shown == true;

    internal void Start(string id, bool sound)
    {
        Close();
        (this.id, plays, loads, blocked, ready, drawn, last, clicks) = (id, false, false, false, 0, 0, 0, new());
        (Refused, Unsure, placed) = (false, false, default);
        if (!OperatingSystem.IsWindows()) return;
        video = new((nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle), folder, id, sound, silent);
        Place();
    }

    internal void Sound(bool on)
    {
        if (OperatingSystem.IsWindows()) video?.Sound(on);
    }

    internal void Jump(double seconds)
    {
        if (OperatingSystem.IsWindows() && video?.Page.Jump(seconds) is { } to)
        {
            clicks.Sent(System.Environment.TickCount64);
            video.Seek(to);
        }
    }

    internal void Close()
    {
        if (video == null || !OperatingSystem.IsWindows()) return;
        video.Visible = false;
        video.Close();
        closing.Add(video.Gone);
        video = null;
        canvas.Visible = false;
    }

    // Once per frame while it is the kind that is tried.
    internal TrailerOrder Tick(TrailerStage stage, string name, long now)
    {
        if (video == null || !OperatingSystem.IsWindows()) return stage.Broken(stage.Source, now);
        Place(); // The canvas can keep its size when the resolution of the screen changes.
        var page = video.Page;
        if (page.Failed)
        {
            (Refused, Unsure) = (page.Refused, page.Unsure);
            return stage.Broken(stage.Source, now);
        }
        if (page.Ended)
        {
            // In the same moment, before YouTube shows what else there is.
            video.Visible = false;
            return stage.Ended(stage.Source);
        }
        if (!page.Ready) return TrailerOrder.None;
        if (ready == 0)
        {
            // First seen, then started.
            (ready, title) = (now, name + " · YouTube");
            stage.Ready(stage.Source, now);
            canvas.Visible = true;
            video.Visible = true;
            if (stage.State != TrailerState.Paused) (plays, _) = (true, Run(true));
            canvas.QueueRedraw();
        }
        if (page.Busy) stage.Ready(stage.Source, now);
        if (page.Shown && stage.State == TrailerState.Starts) stage.Shown(stage.Source);
        if (page.Blocked && !blocked)
        {
            blocked = true;
            stage.Muted();
        }
        // The PC slept, or a click with the mouse stopped it. Then Sofaro has to know, or the next press seems to do nothing.
        bool slept = last != 0 && now - last > 1000;
        last = now;
        bool clicked = page.Shown && clicks.Clicked(page.Stopped, plays, now);
        if (plays && (slept || clicked)) stage.Interrupt();
        else if (!plays && clicked) stage.Resume();
        bool play = stage.State != TrailerState.Paused;
        // After a click the page is there already.
        if (clicked && play != plays)
        {
            plays = play;
            canvas.QueueRedraw();
        }
        if (play != plays)
        {
            plays = play;
            Run(play);
            canvas.QueueRedraw();
        }
        bool wait = play && (!page.Shown || page.Busy) && now - ready >= LoadingMs;
        if (wait != loads || Math.Abs(page.At - drawn) > .2)
        {
            (loads, drawn) = (wait, page.At);
            canvas.QueueRedraw();
        }
        return TrailerOrder.None;
    }

    private bool Run(bool on)
    {
        if (!OperatingSystem.IsWindows()) return false;
        clicks.Sent(System.Environment.TickCount64);
        if (on) video!.Play();
        else video!.Pause();
        return on;
    }

    private void Place()
    {
        if (video == null || !OperatingSystem.IsWindows()) return;
        var place = Points(canvas);
        if (place == placed) return;
        placed = place;
        video.Place(new(place.X, place.Y, place.Width, place.Height));
        canvas.QueueRedraw();
    }

    // Real points of the window. The canvas is stretched.
    private static (int X, int Y, int Width, int Height) Points(Control canvas)
    {
        var frame = Look.TrailerFrame(canvas.Size.X, canvas.Size.Y, Look.TextFactor);
        float scale = canvas.GetWindow().Size.Y / canvas.Size.Y;
        return ((int)MathF.Round(frame.X * scale), (int)MathF.Round(frame.Y * scale), (int)MathF.Round(frame.Width * scale), (int)MathF.Round(frame.Height * scale));
    }

    internal static bool Fits(Control canvas) => OperatingSystem.IsWindows() && Points(canvas) is var place && WebVideo.IsLargeEnough(place.Width, place.Height);

    private void Draw()
    {
        canvas.DrawRect(new(Vector2.Zero, canvas.Size), Look.Black);
        paint.Back(title.ReplaceLineEndings(" "), !plays ? " · Paused" : loads ? " · Loading…" : "");
        if (!OperatingSystem.IsWindows() || video?.Page is not { Shown: true, Length: > 0 } page) return;
        var frame = Look.TrailerFrame(canvas.Size.X, canvas.Size.Y, Look.TextFactor);
        var line = new Rect2(frame.X, canvas.Size.Y - Look.TrailerProgress, frame.Width, Look.TrailerProgressHeight);
        canvas.DrawRect(line, Look.SideTrack);
        canvas.DrawRect(new(line.Position, new(line.Size.X * (float)Math.Clamp(page.At / page.Length, 0, 1), line.Size.Y)), Look.White);
    }

    // Sofaro closes. What is still in use goes at the next start.
    internal void Delete()
    {
        Close();
        try
        {
            Task.WaitAll([.. closing], 1000);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AggregateException) { }
    }
}
