using Godot;

namespace Sofaro.Shell;

// Text and buttons on a canvas, the same on every screen. OverPicture: covers or the room can lie behind it.
internal sealed class Paint(Control canvas, Look.Fonts fonts, bool overPicture = false)
{
    private readonly StyleBoxFlat solid = Box(true, Look.Radius, 0), outline = Box(false, Look.Radius, Look.Outline),
        ring = Box(false, Look.Radius + Look.RingGap + Look.RingWidth, Look.RingWidth);
    private StyleBoxFlat? chosen;

    // The selected button answers the press (PressShow): a little smaller and darker while it is down. Only what shows one is drawn again.
    private static readonly List<Paint> answering = [];
    private static float depth;
    private static bool still;
    private bool answers;
    internal static void Press(float now, bool reducedMotion)
    {
        if (now == depth) return;
        (depth, still) = (now, reducedMotion);
        foreach (var one in answering) one.Again();
    }
    private void Again()
    {
        if (canvas.IsVisibleInTree()) canvas.QueueRedraw();
    }
    private Texture2D[]? glows;

    // The frame of a selected row.
    internal void Chosen(Rect2 box)
    {
        if (chosen == null)
        {
            chosen = Box(true, Look.Radius + Look.RingWidth, Look.RingWidth);
            chosen.BorderColor = Look.White;
        }
        canvas.DrawStyleBox(Look.Framed(chosen), box);
    }

    // Black with two soft lights, behind every screen that covers the games.
    internal void Ground()
    {
        canvas.DrawRect(new(Vector2.Zero, canvas.Size), Look.Black);
        glows ??= [.. Look.SettingsGlows.Select(glow => Look.Glowing(glow.Colour))];
        for (int i = 0; i < glows.Length; i++)
        {
            var (_, centre, radius) = Look.SettingsGlows[i];
            canvas.DrawTextureRect(glows[i], new(centre * canvas.Size - radius, radius * 2), false, Look.GlowLeft);
        }
    }

    private readonly Dictionary<(bool, bool), Texture2D> shades = [];

    // Instead of the ground, where the room lies behind.
    internal void Room(bool beside)
    {
        if (!beside && Look.HighContrast)
        {
            Ground();
            return;
        }
        var kind = (beside, Look.HighContrast);
        if (!shades.TryGetValue(kind, out var shade)) shades[kind] = shade = Look.RoomShade(beside, Look.HighContrast);
        canvas.DrawTextureRect(shade, new(Vector2.Zero, canvas.Size), false);
    }

    // The parts of a screen on its left side, up to where the rows begin. Returns where they end.
    internal float Groups(string[] groups, int current, float top, float rows = Look.SettingsLeft)
    {
        float item = Look.Grown(Look.SideItem, 44, Look.TextFactor);
        int body = Look.TextSize(Look.DetailsBody);
        if (groups.Length == 0) return top;
        // Those that would run into the hints wait until one of them is chosen. Very large text has room for five.
        int fits = Math.Clamp((int)((canvas.Size.Y - Look.DetailsHintSpace - top) / item), 1, groups.Length), first = Look.FirstRow(current, groups.Length, fits);
        for (int i = first; i < first + fits; i++)
        {
            float y = top + (i - first) * item;
            canvas.DrawRect(new(Look.Margin, y, Look.SideLine, item), i == current ? Look.White : Look.SideTrack);
            Line(fonts.Strong, Look.Shorten(groups[i], rows - Look.Margin - 2 * Look.SideText, t => Width(fonts.Strong, t, body)), body, Look.Margin + Look.SideLine + Look.SideText, y + item / 2,
                i == current ? Look.White : Look.Muted);
        }
        return top + fits * item;
    }

    internal static float Width(Font font, string text, int pixels) => font.GetStringSize(text, fontSize: pixels).X;

    // Returns where the text ends.
    // Plain: it stands on a ground of its own.
    internal float Line(Font font, string text, int pixels, float x, float centre, Color colour, bool plain = false)
    {
        float baseline = centre + (font.GetAscent(pixels) - font.GetDescent(pixels)) / 2;
        if (overPicture && Look.Grounded && !plain && text != "")
            canvas.DrawRect(new(x - Look.GroundSide, baseline - pixels * Look.GroundAbove, Width(font, text, pixels) + 2 * Look.GroundSide, pixels * (Look.GroundAbove + Look.GroundBelow)), Look.Ground);
        canvas.DrawString(font, new(x, baseline), text, fontSize: pixels, modulate: colour);
        return x + Width(font, text, pixels);
    }

    internal float Button(string label, float x, float y, bool active, bool play = false, bool ringed = false)
    {
        int pixels = Look.TextSize(Look.Button);
        float start = x + Look.PaddingLeft;
        float text = start + (play ? Look.TriangleWidth + Look.TriangleGap : 0);
        float end = text + Width(fonts.Strong, label, pixels) + Look.PaddingRight;
        float height = Look.ButtonSize(Look.TextFactor);
        var box = new Rect2(x, y, end - x, height);
        (outline.DrawCenter, outline.BgColor, outline.BorderColor) = (Look.Grounded, Look.Ground, Look.Text);
        if (active)
        {
            if (!answers) answering.Add(this);
            answers = true;
            solid.BgColor = Look.White.Lerp(Look.Black, depth * Look.PressedDark);
        }
        canvas.DrawStyleBox(active ? solid : outline, active && !still ? box.Grow(-depth * Look.PressedBy) : box);
        if (active && ringed) canvas.DrawStyleBox(Look.Framed(ring, filled: false), box.Grow(Look.RingGap + Look.RingWidth));
        float centre = y + height / 2;
        if (play)
        {
            Vector2 top = new(start, centre - Look.TriangleHeight / 2);
            Vector2 tip = new(start + Look.TriangleWidth, centre);
            Vector2 bottom = new(start, centre + Look.TriangleHeight / 2);
            var colour = active ? Look.Ink : Look.Text;
            canvas.DrawColoredPolygon([top, tip, bottom], colour);
            canvas.DrawPolyline([top, tip, bottom, top], colour, Look.TriangleStroke, true);
        }
        Line(fonts.Strong, label, pixels, text, centre, active ? Look.Ink : Look.Text, plain: true);
        return end;
    }

    // Behind something that is drawn and not written.
    internal void Ground(Rect2 box)
    {
        if (overPicture && Look.Grounded) canvas.DrawRect(box, Look.Ground);
    }

    // Returns its left edge.
    internal float Chevron(float left, float centre, int direction, bool active)
    {
        float tip = direction > 0 ? left + Look.ChevronWidth : left, back = direction > 0 ? left : left + Look.ChevronWidth;
        float half = Look.ChevronHeight / 2f;
        canvas.DrawPolyline([new(back, centre - half), new(tip, centre), new(back, centre + half)],
            active ? Look.White : Look.Faint, Look.ChevronStroke, true);
        return left;
    }

    // An arrow up or down beside a list with more rows than fit.
    internal void More(Vector2 at, int direction)
    {
        float half = Look.ChevronHeight / 2f, depth = Look.ChevronWidth * direction / 2f;
        Ground(new(at.X - half - Look.GroundSide, at.Y - Look.ChevronWidth / 2f - Look.GroundSide, 2 * (half + Look.GroundSide), Look.ChevronWidth + 2 * Look.GroundSide));
        canvas.DrawPolyline([at + new Vector2(-half, -depth), at + new Vector2(0, depth), at + new Vector2(half, -depth)],
            Look.White, Look.ChevronStroke, true);
    }

    // The arrow and the name of the screen behind this one, at the top left.
    // After stays readable when the name has to be cut.
    internal void Back(string name, string after = "")
    {
        float tip = Look.Margin + Look.ArrowLeft, right = tip + Look.ArrowWidth, half = Look.ArrowHeight / 2f;
        Ground(new(tip - Look.GroundSide, Look.ClockY - half - Look.GroundSide, Look.ArrowWidth + 2 * Look.GroundSide, Look.ArrowHeight + 2 * Look.GroundSide));
        canvas.DrawPolyline([new(right, Look.ClockY - half), new(tip, Look.ClockY), new(right, Look.ClockY + half)],
            Look.Text, Look.ArrowStroke, true);
        int pixels = Look.TextSize(Look.DetailsBody);
        Line(fonts.Strong, Look.Shorten(name, Look.DetailsWidth - Look.ArrowText - (after == "" ? 0 : Width(fonts.Strong, after, pixels)), t => Width(fonts.Strong, t, pixels)) + after, pixels,
            Look.Margin + Look.ArrowText, Look.ClockY, Look.Text);
    }

    private static StyleBoxFlat Box(bool filled, int radius, int border)
    {
        var box = new StyleBoxFlat { BgColor = Look.White, DrawCenter = filled, BorderColor = Look.Text };
        box.SetCornerRadiusAll(radius);
        box.SetBorderWidthAll(border);
        return box;
    }
}
