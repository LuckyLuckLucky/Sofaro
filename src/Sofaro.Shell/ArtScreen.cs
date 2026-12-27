using Godot;

namespace Sofaro.Shell;

internal sealed record ArtText(string Title, string? About, string Line);

// One game over the whole screen: its large picture, its logo or title, and two lines. Clock and hints come from home, which lies above.
internal sealed class ArtScreen
{
    private readonly Control root = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Control canvas = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly TextureRect[] places = [Place(), Place()]; // The old picture below, the new one above it.
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private ArtText? text;
    private Texture2D? logo;
    private bool waits;
    private float factor, seen = 1;

    private static TextureRect Place() => new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore, TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps };

    internal ArtScreen(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts, overPicture: true);
        parent.AddChild(root);
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        foreach (var place in places) root.AddChild(place);
        root.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.Draw += () => root.DrawRect(new(Vector2.Zero, root.Size), Look.Black);
        canvas.Draw += Draw;
        root.Resized += () =>
        {
            root.QueueRedraw();
            canvas.QueueRedraw();
            foreach (var place in places) Put(place);
        };
    }

    // In points of the window. The canvas is stretched, on a large television more than twice.
    internal Vector2I Room
    {
        get
        {
            var size = root.Size * root.GetViewportTransform().Scale;
            return new(Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y));
        }
    }

    internal float Wide(string text) => Paint.Width(fonts.Regular, text, Look.TextSize(Look.DetailsValue));

    internal void Open() => root.Visible = true;

    internal void Close()
    {
        root.Visible = false;
        foreach (var place in places) Free(place);
        (text, logo, seen) = (null, null, 1);
    }

    internal void Say(ArtText next, Texture2D? logo, bool waits)
    {
        if (next == text && logo == this.logo && waits == this.waits && factor == Look.TextFactor) return;
        (text, this.logo, this.waits, factor) = (next, logo, waits, Look.TextFactor);
        canvas.QueueRedraw();
    }

    // The new picture comes over the old one.
    internal void Show(Texture2D? picture, bool full, bool still)
    {
        Free(places[0]);
        (places[0].Texture, places[1].Texture) = (places[1].Texture, picture);
        places[0].SetMeta("full", places[1].HasMeta("full") && places[1].GetMeta("full").AsBool());
        places[1].SetMeta("full", full);
        foreach (var place in places) Put(place);
        seen = still || picture == null && places[0].Texture == null ? 1 : 0;
        canvas.QueueRedraw();
        Fade();
    }

    internal void Tick(float delta)
    {
        if (seen >= 1) return;
        seen = Math.Min(1, seen + delta / Look.ArtSeconds);
        Fade();
    }

    private void Fade()
    {
        places[0].SelfModulate = Look.Faded(places[1].Texture == null || !places[1].GetMeta("full").AsBool() ? 1 - seen : 1);
        places[1].SelfModulate = Look.Faded(seen);
        if (seen < 1) return;
        Free(places[0]);
        canvas.QueueRedraw();
    }

    private void Put(TextureRect place)
    {
        bool full = place.HasMeta("full") && place.GetMeta("full").AsBool();
        place.StretchMode = full ? TextureRect.StretchModeEnum.KeepAspectCovered : TextureRect.StretchModeEnum.KeepAspectCentered;
        (place.Position, place.Size) = full ? (Vector2.Zero, root.Size) : (Look.ArtBeside.Position * root.Size, Look.ArtBeside.Size * root.Size);
    }

    private static void Free(TextureRect place)
    {
        var old = place.Texture;
        place.Texture = null;
        old?.Dispose();
    }

    private void Draw()
    {
        // Neither a picture nor a cover: the soft light of the menus instead of nothing at all.
        if (places[1].Texture == null && seen >= 1) paint.Ground();
        foreach (var (points, colours) in Look.ArtShade(canvas.Size)) canvas.DrawPolygon(points, colours);
        if (text is not { } now) return;
        int size = Look.TitleSize(Look.ArtTitle), body = Look.TextSize(Look.Body), small = Look.TextSize(Look.DetailsValue);
        float line = body * Look.BodyLeading, y = canvas.Size.Y - Look.ArtFoot * Look.TextFactor;
        paint.Line(fonts.Regular, Look.Shorten(now.Line, Look.ArtLine, one => Paint.Width(fonts.Regular, one, body)), body, Look.Margin, y - line / 2, Look.Text);
        y -= line;
        if (now.About != null)
        {
            paint.Line(fonts.Regular, Look.Shorten(now.About, Look.ArtLine, one => Paint.Width(fonts.Regular, one, small)), small, Look.Margin, y - line / 2, Look.Dim);
            y -= line;
        }
        y -= Look.MessageGap;
        if (logo != null)
        {
            var (wide, high) = Core.LogoShape.Fit(logo.GetWidth(), logo.GetHeight(), Look.ArtLine, Look.LogoHeight * 1.2f * size);
            canvas.DrawTextureRect(logo, new(new(Look.Margin, y - high), new(wide, high)), false);
            return;
        }
        if (waits) return;
        var (lines, scale) = Look.FitTitle(now.Title, Look.ArtLine, one => Paint.Width(fonts.Heading, one, size));
        canvas.DrawSetTransform(new(Look.Margin + Look.DetailsIndent, y - lines.Length * size * scale), 0, Vector2.One * scale);
        for (int i = 0; i < lines.Length; i++) paint.Line(fonts.Heading, lines[i], size, 0, (i + .5f) * size, Look.Text);
        canvas.DrawSetTransform(Vector2.Zero);
    }
}
