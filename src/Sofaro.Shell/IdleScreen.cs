using System.Diagnostics;
using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Covers;

namespace Sofaro.Shell;

// The screensaver: the player's own games, one after the other. Only what lies on this PC. Made when it is needed for the first time.
internal sealed class IdleScreen(Desk desk, Control parent, Look.Fonts fonts) : IDisposable
{
    private const int Tries = 60; // So many games without a picture one worker passes over. Then the next one goes on.
    private const float High = .62f, Wide = .72f, TitleGap = .045f;

    private sealed record Found(string Title, Image Picture, double Form, bool Points);
    private sealed record Shown(string Title, ImageTexture Texture, double Form, bool Points);

    private readonly IdleWatch watch = new();
    private Control? canvas;
    private TextureRect[] places = [];
    private Paint paint = null!;
    private IdleBag? bag; // While a picture is loaded it belongs to the worker.
    private Dictionary<string, string> titles = [];
    private Task<(Found? Picture, bool Over)>? loading;
    private Shown? now, next;
    private bool empty;
    private double clock;
    private long last;
    private int picture;
    private IdleFrame frame;

    internal bool Open => watch.Open;
    internal string Trace => $"Idle,{(now == null ? "" : now.Title)}";

    // Once per frame. After is the time without a press in milliseconds, 0 for never. True when it has just ended.
    internal bool Tick(bool free, int after)
    {
        long time = System.Environment.TickCount64;
        if (watch.Prepares(free, desk.IdleMs, after, time) && bag == null) Gather();
        bool was = watch.Open;
        if (watch.Tick(free, desk.IdleMs, after, time))
        {
            if (was)
            {
                Close();
                return true;
            }
            if (bag == null) Gather();
            Build();
            (canvas!.Visible, clock, picture, last) = (true, 0, 0, Stopwatch.GetTimestamp());
        }
        else if (!was && bag != null && !watch.Prepares(free, desk.IdleMs, after, time)) Close(); // A press came just before it began.
        if (watch.Open) Play();
        return false;
    }

    // Which games there are. The ones played last, and all without a day: never played, or only hours from before Sofaro.
    private void Gather()
    {
        var games = desk.Games.View.Games.Games;
        titles = games.ToDictionary(game => game.Id, game => game.Title ?? game.Id, StringComparer.Ordinal);
        var hours = desk.Games.View.Hours(desk.Sessions.History);
        bag = new([.. games.Where(game => hours.GetValueOrDefault(game.Id).Last != null).OrderByDescending(game => hours[game.Id].Last).Take(60).Select(game => game.Id)],
            [.. games.Where(game => hours.GetValueOrDefault(game.Id).Last == null).Select(game => game.Id)], Random.Shared);
        empty = false;
        Load();
    }

    private void Load()
    {
        var (from, names, profile, view) = (bag!, titles, desk.Folder, desk.Games.View);
        loading = Task.Run(() =>
        {
            var found = from.Find(id => Picture(profile, id, view.Parts(id)) is var (image, points)
                ? new Found(names[id], image, image.GetWidth() / (double)image.GetHeight(), points) : null, Tries, out bool over);
            return (found, over);
        });
    }

    // A title screen or a scene if one is here, otherwise the cover.
    private static (Image Picture, bool Points)? Picture(string profile, string id, IEnumerable<string> parts)
    {
        try
        {
            var kept = GamePictures.Kept(profile, id);
            if (kept.Length > 0)
            {
                var image = new Image();
                // Small ones have hard points, large ones are photographs.
                if (image.LoadPngFromBuffer(kept[Random.Shared.Next(kept.Length)]) == Error.Ok && !image.IsEmpty())
                {
                    bool points = image.GetWidth() <= 640 && image.GetHeight() <= 640;
                    if (!points) image.GenerateMipmaps();
                    return (image, points);
                }
                image.Dispose();
            }
            return PictureScreen.CoverOf(profile, parts) is { } cover ? (cover, false) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private void Build()
    {
        if (canvas != null) return;
        canvas = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        paint = new(canvas, fonts);
        // Behind everything of its own and in front of all pages.
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var shader = new Shader { Code = Look.PictureShader };
        places = [.. Enumerable.Range(0, 2).Select(_ => new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, Material = new ShaderMaterial { Shader = shader } })];
        foreach (var place in places) canvas.AddChild(place);
        canvas.Draw += Draw;
    }

    private void Play()
    {
        long time = Stopwatch.GetTimestamp();
        // After the PC has slept it goes on where it was.
        clock += Math.Min(Stopwatch.GetElapsedTime(last, time).TotalSeconds, .25);
        last = time;
        if (loading is { IsCompleted: true } done)
        {
            loading = null;
            var (found, over) = done.IsCompletedSuccessfully ? done.Result : (null, true);
            var shown = found == null ? null : new Shown(found.Title, ImageTexture.CreateFromImage(found.Picture), found.Form, found.Points);
            found?.Picture.Dispose();
            if (shown == null) empty |= over;
            else if (now == null) (now, clock) = (shown, picture * IdleShow.Each);
            else next = shown;
        }
        if (loading == null && !empty && (now == null || next == null)) Load();
        // All files are gone since it began. The last picture comes again at another place, so it never stands still.
        if (empty && next == null) next = now;
        // The next picture is not there yet: this one stays.
        if (now == null || next == null) clock = Math.Min(clock, (picture + 1) * IdleShow.Each - IdleShow.Fade);
        frame = IdleShow.At(clock, desk.Settings.ReducedMotion);
        if (frame.Picture > picture && next != null)
        {
            if (!ReferenceEquals(now, next)) now!.Texture.Dispose();
            (now, next, picture) = (next, null, frame.Picture);
        }
        Place(places[0], now, frame.X, frame.Y, frame.Size, 1 - frame.Blend);
        Place(places[1], next, frame.NextX, frame.NextY, frame.NextSize, frame.Blend);
        canvas!.QueueRedraw();
    }

    // The middle of the picture. The title below belongs to it, so both together stand in the middle of the screen.
    private Vector2 Middle(float x, float y) => new(canvas!.Size.X * (.5f + x), canvas.Size.Y * (.5f - TitleGap + y));

    private Vector2 SizeOf(Shown shown, float size)
    {
        float high = Math.Min(canvas!.Size.Y * High, canvas.Size.X * Wide / (float)shown.Form) * size;
        return new(high * (float)shown.Form, high);
    }

    private void Place(TextureRect place, Shown? shown, float x, float y, float size, float bright)
    {
        place.Visible = shown != null && bright > 0;
        if (shown == null) return;
        var box = SizeOf(shown, size);
        place.Texture = shown.Texture;
        (place.Position, place.Size) = (Middle(x, y) - box / 2, box);
        place.TextureFilter = shown.Points ? CanvasItem.TextureFilterEnum.Linear : CanvasItem.TextureFilterEnum.LinearWithMipmaps;
        var material = (ShaderMaterial)place.Material;
        material.SetShaderParameter("bright", bright);
        material.SetShaderParameter("points", shown.Points);
    }

    private void Draw()
    {
        // Without any picture the screen only gets darker, so nobody has to wonder where everything is.
        canvas!.DrawRect(new(Vector2.Zero, canvas.Size), now == null ? Look.IdleShade : Look.Black);
        Title(now, frame.X, frame.Y, 1 - frame.Blend);
        Title(next, frame.NextX, frame.NextY, frame.Blend);
    }

    private void Title(Shown? shown, float x, float y, float bright)
    {
        if (shown == null || bright <= 0) return;
        int pixels = Look.TextSize(Look.DetailsBody);
        var name = Look.Shorten(shown.Title.ReplaceLineEndings(" "), canvas!.Size.X * Wide, text => Paint.Width(fonts.Strong, text, pixels));
        var middle = Middle(x, y);
        // Under the largest size the picture has, so the title does not move with it.
        paint.Line(fonts.Strong, name, pixels, middle.X - Paint.Width(fonts.Strong, name, pixels) / 2, middle.Y + SizeOf(shown, 1).Y / 2 + canvas.Size.Y * TitleGap, Look.Faded(Look.Muted, bright));
    }

    private void Close()
    {
        // A picture nobody will see. It is not left to the finalizer.
        loading?.ContinueWith(done => done.Result.Picture?.Picture.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        foreach (var place in places) place.Texture = null;
        now?.Texture.Dispose();
        if (!ReferenceEquals(now, next)) next?.Texture.Dispose();
        (loading, now, next, bag) = (null, null, null, null);
        if (canvas != null) canvas.Visible = false;
    }

    public void Dispose()
    {
        var work = loading;
        Close();
        // No worker touches Godot after this.
        try { work?.Wait(2000); }
        catch (AggregateException) { }
    }
}
