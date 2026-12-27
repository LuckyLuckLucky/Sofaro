using System.Diagnostics;
using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Covers;

namespace Sofaro.Shell;

// The pictures of a game on the stage of a trailer, drawn live. TrailerStage decides, PictureShow says what is seen when.
internal sealed class PictureScreen
{
    private readonly Control canvas = new() { Visible = false };
    private readonly TextureRect[] places = [new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize }, new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize }];
    private readonly Paint paint;
    private readonly string profile;
    private GamePictures? pictures; // Made with the first ones: the start of Sofaro has no time for it.
    private readonly List<(ImageTexture Texture, double Form, bool Points)> shown = [];
    private CancellationTokenSource? stop;
    private Task<(List<Image> Screens, Image? Cover, bool None)>? loading;
    private bool handheld, plays, still;
    private PictureShow? show;
    private TrailerClock clock = new();
    private string title = "";

    internal PictureScreen(Control parent, Look.Fonts fonts, string profile)
    {
        this.profile = profile;
        paint = new(canvas, fonts);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        foreach (var place in places) canvas.AddChild(place);
        canvas.Draw += Draw;
    }

    // The last game that was looked for has none at all.
    internal bool None { get; private set; }

    // Art: the large picture of the game, for one without any others.
    internal void Start(string id, string[] parts, PictureNames? names, bool online, bool still, string? art = null)
    {
        Close();
        None = false;
        (this.still, handheld) = (still, names?.Handheld == true);
        if (pictures == null)
        {
            var shader = new Shader { Code = Look.PictureShader };
            foreach (var place in places) place.Material = new ShaderMaterial { Shader = shader };
        }
        var from = pictures ??= new(Integrations.Trailers.SteamTrailer.CreateClient(), TimeProvider.System, profile);
        stop = new();
        var token = stop.Token;
        loading = Task.Run(async () =>
        {
            var found = await from.Load(id, names, online, token).ConfigureAwait(false);
            List<Image> images = [];
            foreach (var data in found.Pictures)
            {
                if (token.IsCancellationRequested) break;
                var image = new Image();
                if (image.LoadPngFromBuffer(data) == Error.Ok) images.Add(image);
                else image.Dispose();
            }
            if (images.Count == 0 && art != null && !token.IsCancellationRequested) images.AddRange(Shots(art));
            // The cover alone is nothing new, the case beside the text shows it.
            return (images, images.Count > 0 ? CoverOf(profile, parts) : null, found.None && names != null);
        }, token);
    }

    private static List<Image> Shots(string art)
    {
        List<Image> shots = [];
        if (ArtPictures.Read(art) is not { } whole) return shots;
        using (whole)
            foreach (var (x, y, width, height) in PictureShow.Shots(whole.GetWidth(), whole.GetHeight()))
            {
                var shot = whole.GetRegion(new(x, y, width, height));
                shot.GenerateMipmaps();
                shots.Add(shot);
            }
        return shots;
    }

    // The same one as on the case. With smaller copies of itself, so it can be drawn at any size. On a worker.
    internal static Image? CoverOf(string profile, IEnumerable<string> parts)
    {
        try
        {
            if (CoverWorker.Files(profile, parts).Select(file => file.Path).FirstOrDefault() is not { } path) return null;
            var image = new Image();
            var data = File.ReadAllBytes(path);
            bool fine = (path.EndsWith(".png", StringComparison.Ordinal) ? image.LoadPngFromBuffer(data) : image.LoadJpgFromBuffer(data)) == Error.Ok;
            if (!fine)
            {
                image.Dispose();
                return null;
            }
            image.GenerateMipmaps();
            return image;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal void Jump(int step)
    {
        if (show == null) return;
        clock = new(show.Jump(clock.At, step));
        Change();
    }

    internal void Close()
    {
        stop?.Cancel();
        // Pictures nobody will see. They are not left to the finalizer.
        loading?.ContinueWith(done =>
        {
            foreach (var image in done.Result.Screens) image.Dispose();
            done.Result.Cover?.Dispose();
        }, TaskContinuationOptions.OnlyOnRanToCompletion);
        (stop, loading, show) = (null, null, null);
        canvas.Visible = false;
        foreach (var place in places) place.Texture = null;
        foreach (var (texture, _, _) in shown) texture.Dispose();
        shown.Clear();
    }

    internal TrailerOrder Tick(TrailerStage stage, string name, long now)
    {
        if (show == null)
        {
            if (loading is not { IsCompleted: true } done) return TrailerOrder.None;
            if (!done.IsCompletedSuccessfully || done.Result.Screens.Count == 0)
            {
                None = done is { IsCompletedSuccessfully: true, Result.None: true };
                return stage.Broken(stage.Source, now, None ? TrailerStage.NoPictures : null);
            }
            var (screens, cover, _) = done.Result;
            // Small ones have hard points, large ones are photographs.
            foreach (var image in screens) Add(image, PictureShow.Form(image.GetWidth(), image.GetHeight(), handheld), image.GetWidth() <= 640 && image.GetHeight() <= 640);
            if (cover != null) Add(cover, cover.GetWidth() / (double)cover.GetHeight(), false);
            (loading, show, clock, title) = (null, new(shown.Count, still), new(), name);
            stage.Shown(stage.Source);
            canvas.Visible = true;
        }
        bool play = stage.State == TrailerState.Plays;
        bool changed = play != plays;
        plays = play;
        clock.Tick(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, null, play);
        if (clock.Slept) return stage.Interrupt();
        if (play || changed) Change();
        return clock.At >= show.Length ? stage.Ended(stage.Source) : TrailerOrder.None;
    }

    private void Add(Image image, double form, bool points)
    {
        shown.Add((ImageTexture.CreateFromImage(image), form, points));
        image.Dispose();
    }

    private void Change()
    {
        var now = show!.At(clock.At);
        Place(places[0], now.Picture, now.Size, 1 - now.Blend);
        Place(places[1], now.Next, now.NextSize, now.Blend);
        canvas.QueueRedraw();
    }

    private void Place(TextureRect place, int? picture, float size, float bright)
    {
        place.Visible = picture != null;
        if (picture is not { } at) return;
        var (texture, form, points) = shown[at];
        var frame = Look.TrailerFrame(canvas.Size.X, canvas.Size.Y, Look.TextFactor);
        float height = Math.Min(frame.Height, frame.Width / (float)form) * size, width = height * (float)form;
        place.Texture = texture;
        (place.Position, place.Size) = (new(frame.X + (frame.Width - width) / 2, frame.Y + (frame.Height - height) / 2), new(width, height));
        place.TextureFilter = points ? CanvasItem.TextureFilterEnum.Linear : CanvasItem.TextureFilterEnum.LinearWithMipmaps;
        var material = (ShaderMaterial)place.Material;
        material.SetShaderParameter("bright", bright);
        material.SetShaderParameter("points", points);
    }

    // One part of the line for each picture.
    private void Draw()
    {
        canvas.DrawRect(new(Vector2.Zero, canvas.Size), Look.Black);
        if (show == null) return;
        paint.Back(title.ReplaceLineEndings(" "), plays ? "" : " · Paused");
        var frame = Look.TrailerFrame(canvas.Size.X, canvas.Size.Y, Look.TextFactor);
        float part = (frame.Width - (show.Count - 1) * Look.PictureGap) / show.Count;
        for (int i = 0; i < show.Count; i++)
        {
            var line = new Rect2(frame.X + i * (part + Look.PictureGap), canvas.Size.Y - Look.TrailerProgress, part, Look.TrailerProgressHeight);
            float done = (float)Math.Clamp(clock.At / PictureShow.Each - i, 0, 1);
            canvas.DrawRect(line, Look.SideTrack);
            canvas.DrawRect(new(line.Position, new(part * (still && done > 0 || still && i == 0 ? 1 : done), line.Size.Y)), Look.White);
        }
    }
}
