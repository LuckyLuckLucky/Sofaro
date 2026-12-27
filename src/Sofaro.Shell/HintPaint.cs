using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// Draws one button symbol with its label. Every hint and the preview in the settings use it.
internal sealed class HintPaint(Control canvas, Look.Fonts fonts, Paint paint)
{
    private const float Mark = 6.5f, Stroke = 2.2f, Dot = 2.6f, Spread = 7.5f, Pressed = 4.2f;
    private readonly StyleBoxFlat pill = Pill();

    // How much room it needs, the same as Draw takes.
    internal float Width(HintKey key, string label, Hint hint, Core.PadPlan swap)
    {
        return SymbolWidth(key, hint, swap) + Look.KeyGap + Paint.Width(fonts.Strong, label, Look.TextSize(Look.Hints));
    }

    internal float SymbolWidth(HintKey key, Hint hint, Core.PadPlan swap)
    {
        var name = Keys.Name(key, hint, swap);
        return key is HintKey.Change or HintKey.Scroll ? Look.KeySize * 1.5f : hint == Hint.Keyboard ? Paint.Width(fonts.Strong, name, Look.TextSize(Look.Hints))
            : Keys.FaceOf(key, swap) == Face.None ? Paint.Width(fonts.Strong, name, Look.TextSize(Look.Symbol)) + Look.KeySize / 2f : Look.KeySize;
    }

    // Returns where the label ends.
    internal float Draw(HintKey key, string label, float x, float y, Hint hint, Core.PadPlan swap)
    {
        x = Symbol(key, x, y, hint, swap) + Look.KeyGap;
        return paint.Line(fonts.Strong, label, Look.TextSize(Look.Hints), x, y, Look.Text);
    }

    internal float Symbol(HintKey key, float x, float y, Hint hint, Core.PadPlan swap)
    {
        if (hint != Hint.Keyboard || key is HintKey.Change or HintKey.Scroll) paint.Ground(new(x - Look.GroundSide, y - Look.KeySize / 2f - 2, SymbolWidth(key, hint, swap) + 2 * Look.GroundSide, Look.KeySize + 4));
        if (key is HintKey.Change or HintKey.Scroll) return Arrows(x, y, key == HintKey.Scroll);
        var name = Keys.Name(key, hint, swap);
        if (hint == Hint.Keyboard)
            return paint.Line(fonts.Strong, name, Look.TextSize(Look.Hints), x, y, Look.Muted);

        var face = Keys.FaceOf(key, swap);
        int pixels = Look.TextSize(Look.Symbol);
        if (face == Face.None)
        {
            float width = Paint.Width(fonts.Strong, name, pixels) + Look.KeySize / 2f;
            Box(x, y, width);
            paint.Line(fonts.Strong, name, pixels, x + Look.KeySize / 4f, y, Look.Text, plain: true);
            return x + width;
        }
        var centre = new Vector2(x + Look.KeySize / 2f, y);
        if (hint == Hint.Neutral) Diamond(centre, face);
        else
        {
            canvas.DrawCircle(centre, Look.KeySize / 2f, Look.Text, false, Look.Outline, true);
            if (hint == Hint.PlayStation) Shape(centre, face, Look.Text);
            else paint.Line(fonts.Strong, name, pixels, centre.X - Paint.Width(fonts.Strong, name, pixels) / 2, y, Look.Text, plain: true);
        }
        return x + Look.KeySize;
    }

    // One face button of the page that tests a controller. It is filled while it is held.
    internal void Button(Vector2 centre, HintKey key, Hint hint, bool down)
    {
        var colour = down ? Look.Ink : Look.Text;
        canvas.DrawCircle(centre, Look.PadFace, down ? Look.White : Look.Muted, down, down ? -1 : Look.Outline, true);
        var name = Keys.Name(key, hint, plan: false);
        if (hint == Hint.PlayStation) Shape(centre, Keys.FaceOf(key, plan: false), colour);
        else if (name != "") paint.Line(fonts.Strong, name, Look.PadSmall, centre.X - Paint.Width(fonts.Strong, name, Look.PadSmall) / 2, centre.Y, colour, plain: true);
    }

    // All four face buttons, the right one filled. True on every pad, whatever is printed on it.
    private void Diamond(Vector2 centre, Face face)
    {
        foreach (var (at, side) in new[] { (Vector2.Down, Face.Bottom), (Vector2.Right, Face.Right), (Vector2.Left, Face.Left), (Vector2.Up, Face.Top) })
            canvas.DrawCircle(centre + at * Spread * 1.3f, side == face ? Pressed : Dot, side == face ? Look.Text : Look.Muted, true, -1, true);
    }

    private void Shape(Vector2 centre, Face face, Color colour)
    {
        switch (face)
        {
            case Face.Bottom:
                Vector2 rising = new(Mark, -Mark), falling = new(Mark, Mark);
                canvas.DrawLine(centre - rising, centre + rising, colour, Stroke, true);
                canvas.DrawLine(centre - falling, centre + falling, colour, Stroke, true);
                break;
            case Face.Right:
                canvas.DrawCircle(centre, Mark, colour, false, Stroke, true);
                break;
            case Face.Left:
                Closed(centre, colour, new(-Mark, -Mark), new(Mark, -Mark), new(Mark, Mark), new(-Mark, Mark));
                break;
            default:
                Closed(centre + Vector2.Up, colour, new(0, -Mark), new(Mark, Mark * .8f), new(-Mark, Mark * .8f));
                break;
        }
    }

    private void Closed(Vector2 centre, Color colour, params Vector2[] points)
    {
        var line = points.Append(points[0]).Select(p => centre + p).ToArray();
        canvas.DrawPolyline(line, colour, Stroke, true);
    }

    private float Arrows(float x, float y, bool upright)
    {
        float width = Look.KeySize * 1.5f;
        Box(x, y, width);
        var centre = new Vector2(x + width / 2, y);
        foreach (int side in new[] { -1, 1 })
        {
            Vector2 along = (upright ? Vector2.Down : Vector2.Right) * side, across = upright ? Vector2.Right : Vector2.Down;
            canvas.DrawColoredPolygon([centre + along * 12, centre + along * 5 + across * 4.5f, centre + along * 5 - across * 4.5f], Look.Text);
        }
        return x + width;
    }

    private void Box(float x, float y, float width) =>
        canvas.DrawStyleBox(pill, new Rect2(x, y - Look.KeySize / 2f, width, Look.KeySize));

    private static StyleBoxFlat Pill()
    {
        var box = new StyleBoxFlat { DrawCenter = false, BorderColor = Look.Text };
        box.SetCornerRadiusAll(Look.KeySize / 2);
        box.SetBorderWidthAll(Look.Outline);
        return box;
    }
}
