using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// Draws what QuickMenu decides, over a dark, blurred picture of the row, like the home menu.
// Clock and hints are the same on every screen and are drawn by Home.
internal sealed class QuickScreen
{
    private const int BlurWidth = 240;
    private const float Stroke = 2.4f;
    private readonly Control canvas = new() { Visible = false };
    private readonly Look.Fonts fonts;
    private readonly bool clear;
    private readonly Paint paint;
    private readonly StyleBoxFlat selected = Selected();
    private Texture2D? shade;
    private ImageTexture? behind;
    private QuickView? shown;

    // Clear: what lies behind stays as it is, and only the side with the text is dark.
    internal QuickScreen(Control parent, Look.Fonts fonts, bool clear = false)
    {
        this.clear = clear;
        this.fonts = fonts;
        paint = new(canvas, fonts, overPicture: clear);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += canvas.QueueRedraw;
    }

    // Can be called in every frame. Null closes it. The picture is read back and blurred once, when it opens.
    internal void Show(QuickView? view, Func<Texture2D?> picture)
    {
        if (ReferenceEquals(shown, view)) return;
        if (shown == null) behind = picture()?.GetImage() is { } image ? Blur(image) : null;
        shown = view;
        canvas.Visible = view != null;
        if (view == null)
        {
            behind?.Dispose();
            behind = null;
        }
        canvas.QueueRedraw();
    }

    // Halving averages four pixels each time. The cubic enlargement hides the last grid.
    private static ImageTexture? Blur(Image image)
    {
        using (image)
        {
            if (image.IsEmpty()) return null;
            image.Convert(Image.Format.Rgba8);
            while (image.GetWidth() >= 2 * BlurWidth) image.ShrinkX2();
            image.Resize(image.GetWidth() * 2, image.GetHeight() * 2, Image.Interpolation.Cubic);
            return ImageTexture.CreateFromImage(image);
        }
    }

    private void Draw()
    {
        if (shown is not { } view) return;
        var all = new Rect2(Vector2.Zero, canvas.Size);
        if (!clear) canvas.DrawRect(all, Look.Black);
        if (behind != null) canvas.DrawTextureRect(behind, all, false, Look.MenuDim);
        canvas.DrawTextureRect(shade ??= Look.MenuShade(), all, false);

        float factor = Look.TextFactor, line = Look.SettingsLine(factor);
        int body = Look.TextSize(Look.DetailsBody);
        var text = Look.Wrap(view.Text, Look.TitleWidth, t => Paint.Width(fonts.Regular, t, body));
        var place = Look.PlaceQuick(view.Rows.Length, text.Length, canvas.Size.Y, factor);
        Title(view.Title, place.Title, Look.Grown(Look.MenuTitle, 16, factor));
        for (int i = 0; i < text.Length; i++)
            paint.Line(fonts.Regular, text[i], body, Look.Margin, place.Text + (i + .5f) * line, Look.Dim);

        int first = Look.FirstRow(view.Selected, view.Rows.Length, place.Visible);
        float step = place.Row + Look.MenuGap;
        for (int i = 0; i < place.Visible; i++)
            Row(view, view.Rows[first + i], place.Rows + i * step, place.Row, place.Notes, first + i == view.Selected);
        // More rows than fit: arrows beside the list say where they are.
        float beside = Look.Margin + Look.QuickWidth(Look.TextFactor) + Look.ChevronGap;
        if (first > 0) paint.More(new(beside, place.Rows + Look.ChevronHeight), -1);
        if (first + place.Visible < view.Rows.Length)
            paint.More(new(beside, place.Rows + place.Visible * step - Look.MenuGap - Look.ChevronHeight), 1);
    }

    // A long name is drawn smaller, but never too small to read. After that it is cut.
    private void Title(string title, float top, int pixels)
    {
        title = title.ReplaceLineEndings(" ");
        float scale = Math.Max(Look.QuickTitleSmallest, Look.FitScale(Paint.Width(fonts.Heading, title, pixels), Look.TitleWidth));
        title = Look.Shorten(title, Look.TitleWidth / scale, t => Paint.Width(fonts.Heading, t, pixels));
        canvas.DrawSetTransform(new(Look.Margin + Look.DetailsIndent, top + pixels / 2f), 0, Vector2.One * scale);
        paint.Line(fonts.Heading, title, pixels, 0, 0, Look.Text);
        canvas.DrawSetTransform(Vector2.Zero);
    }

    private void Row(QuickView view, QuickRow row, float top, float height, bool notes, bool current)
    {
        float left = Look.Margin - Look.RingWidth, centre = top + height / 2;
        if (current) canvas.DrawStyleBox(Look.Framed(selected), new Rect2(left, top, Look.QuickWidth(Look.TextFactor), height).Grow(Look.RingWidth));
        float icon = left + Look.SettingsPadding;
        Icon(row.Item == QuickItem.Confirm ? view.Subject : row.Item, new(icon + Look.MenuIcon / 2f, centre));

        float text = icon + Look.MenuIcon + Look.MenuIconGap, right = left + Look.QuickWidth(Look.TextFactor) - Look.SettingsPadding;
        int large = Look.TextSize(Look.MenuName), small = Look.TextSize(Look.MenuNote);
        if (row.Value != "") right = Value(row, right, centre, large, current) - Look.ChevronGap;
        bool note = notes && row.Note != "";
        float split = note ? centre + (large - small) * .1f : centre;
        paint.Line(fonts.Strong, Shorten(fonts.Strong, row.Name, large), large, text, note ? split - small * .75f : centre, Look.Text);
        if (note) paint.Line(fonts.Regular, Shorten(fonts.Regular, row.Note, small), small, text, split + large * .7f, Look.Value);

        string Shorten(Font font, string words, int pixels) =>
            Look.Shorten(words, right - text, t => Paint.Width(font, t, pixels));
    }

    // Returns its left edge. The arrows show what left and right still do, as in the settings.
    private float Value(QuickRow row, float right, float centre, int pixels, bool current)
    {
        bool changes = current && (row.Less || row.More);
        if (changes) right = Arrow(right - Look.ChevronWidth, centre, 1, row.More) - Look.ChevronGap;
        var font = current ? fonts.Strong : fonts.Regular;
        float left = right - Paint.Width(font, row.Value, pixels);
        paint.Line(font, row.Value, pixels, left, centre, current ? Look.White : Look.Value);
        return changes ? Arrow(left - Look.ChevronGap - Look.ChevronWidth, centre, -1, row.Less) : left;
    }

    private float Arrow(float left, float centre, int direction, bool active)
    {
        float tip = direction > 0 ? left + Look.ChevronWidth : left, back = direction > 0 ? left : left + Look.ChevronWidth;
        float half = Look.ChevronHeight / 2f;
        canvas.DrawPolyline([new(back, centre - half), new(tip, centre), new(back, centre + half)],
            active ? Look.White : Look.Faint, Look.ChevronStroke, true);
        return left;
    }

    // The signs lie in a box of 30 around the centre and have the line of the home menu.
    private void Icon(QuickItem item, Vector2 centre)
    {
        const float half = Mathf.Pi / 2;
        switch (item)
        {
            case QuickItem.Resume or QuickItem.BackToGame:
                Lines((-6, -10), (11, 0), (-6, 10), (-6, -10));
                break;
            case QuickItem.QuitGame or QuickItem.Force:
                Lines((-9, -9), (9, 9));
                Lines((-9, 9), (9, -9));
                break;
            case QuickItem.Volume:
                Lines((-12, -4), (-7, -4), (0, -10), (0, 10), (-7, 4), (-12, 4), (-12, -4));
                Arc(Vector2.Zero, 6, -.9f, .9f);
                Arc(Vector2.Zero, 12, -.9f, .9f);
                break;
            case QuickItem.Settings:
                Lines((-12, -6), (2, -6));
                Lines((10, -6), (12, -6));
                Lines((-12, 6), (-10, 6));
                Lines((-2, 6), (12, 6));
                Arc(new(6, -6), 3.6f, 0, Mathf.Tau);
                Arc(new(-6, 6), 3.6f, 0, Mathf.Tau);
                break;
            case QuickItem.Quit: // out of the door
                Lines((1, -11), (-10, -11), (-10, 11), (1, 11));
                Lines((-3, 0), (12, 0));
                Lines((7, -5), (12, 0), (7, 5));
                break;
            case QuickItem.Sleep: // a crescent: the outer edge, and the inner one through the same two points
                Arc(Vector2.Zero, 11, .3f, 4.4f);
                Arc(new(6.72f, -6.8f), 10.76f, 1.19f, 3.5f);
                break;
            case QuickItem.Restart:
                Arc(Vector2.Zero, 10.5f, -half + .5f, 3 * half - .3f);
                Lines((-9, -14), (-3, -10), (-8, -5));
                break;
            case QuickItem.ShutDown:
                Arc(Vector2.Zero, 10.5f, -half + .62f, 3 * half - .62f);
                Lines((0, -12), (0, -1));
                break;
            case QuickItem.KeepWaiting:
                Arc(Vector2.Zero, 11, 0, Mathf.Tau);
                Lines((0, -6), (0, 0), (5, 3));
                break;
            case QuickItem.Achievements: // a cup
                Lines((-7, -11), (7, -11), (6, -2), (0, 3), (-6, -2), (-7, -11));
                Lines((0, 3), (0, 10));
                Lines((-6, 10), (6, 10));
                break;
            case QuickItem.Import: // into Sofaro
                Lines((-1, -11), (10, -11), (10, 11), (-1, 11));
                Lines((-12, 0), (3, 0));
                Lines((-2, -5), (3, 0), (-2, 5));
                break;
            case QuickItem.NotNow: // a clock
                Arc(Vector2.Zero, 11, 0, Mathf.Tau);
                Lines((0, -6), (0, 0), (5, 3));
                break;
            case QuickItem.Places: // a shelf with four compartments
                foreach (var (x, y) in new[] { (-10f, -10f), (2f, -10f), (-10f, 2f), (2f, 2f) }) Lines((x, y), (x + 8, y), (x + 8, y + 8), (x, y + 8), (x, y));
                break;
            case QuickItem.Random: // a die
                Lines((-10, -10), (10, -10), (10, 10), (-10, 10), (-10, -10));
                foreach (var (x, y) in new[] { (-5f, -5f), (5f, -5f), (0f, 0f), (-5f, 5f), (5f, 5f) }) canvas.DrawCircle(centre + new Vector2(x, y), 1.8f, Look.Text);
                break;
            case QuickItem.PlayTime: // three bars
                Lines((-11, 11), (12, 11));
                Lines((-7, 7), (-7, 0));
                Lines((0, 7), (0, -10));
                Lines((7, 7), (7, -4));
                break;
            case QuickItem.Profile: // somebody
                Arc(new(0, -5), 5, 0, Mathf.Tau);
                Arc(new(0, 11), 9.5f, Mathf.Pi, Mathf.Tau);
                break;
            case QuickItem.ScreenShot: // a camera
                Lines((-12, -6), (-5, -6), (-3, -10), (3, -10), (5, -6), (12, -6), (12, 9), (-12, 9), (-12, -6));
                Arc(new(0, 1), 5, 0, Mathf.Tau);
                break;
            case QuickItem.Shortcuts or QuickItem.Key: // four buttons
                foreach (var (x, y) in new[] { (0f, -7f), (7f, 0f), (0f, 7f), (-7f, 0f) }) Arc(new(x, y), 3.4f, 0, Mathf.Tau);
                break;
            case QuickItem.Brightness: // a sun
                Arc(Vector2.Zero, 5, 0, Mathf.Tau);
                for (int i = 0; i < 8; i++) Lines((8.5f * Mathf.Cos(i * half / 2), 8.5f * Mathf.Sin(i * half / 2)), (12 * Mathf.Cos(i * half / 2), 12 * Mathf.Sin(i * half / 2)));
                break;
            case QuickItem.BackUp:
                Lines((0, -11), (0, 4));
                Lines((-5, -1), (0, 4), (5, -1));
                Lines((-11, 4), (-11, 11), (11, 11), (11, 4));
                break;
            default:
                Lines((11, 0), (-10, 0));
                Lines((-4, -6), (-10, 0), (-4, 6));
                break;
        }

        void Lines(params (float X, float Y)[] points) =>
            canvas.DrawPolyline([.. points.Select(p => centre + new Vector2(p.X, p.Y))], Look.Text, Stroke, true);
        void Arc(Vector2 at, float radius, float from, float to) =>
            canvas.DrawArc(centre + at, radius, from, to, 32, Look.Text, Stroke, true);
    }

    private static StyleBoxFlat Selected()
    {
        var box = new StyleBoxFlat { BorderColor = Look.White };
        box.SetCornerRadiusAll(Look.Radius + Look.RingWidth);
        box.SetBorderWidthAll(Look.RingWidth);
        return Look.Framed(box); // Never the grey of Godot, even when somebody forgets it while drawing.
    }
}
