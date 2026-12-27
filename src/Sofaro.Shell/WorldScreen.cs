using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// What the main menu and the choice of a console write beside the object: names at the top, a large title, a line and buttons.
internal sealed record WorldText(string[] Tabs, int Tab, string Title, string Line, string[] Buttons, int Button, bool Plays, string Foot = "", string FootName = "");

internal sealed class WorldScreen
{
    private readonly Control canvas = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private WorldText? text;
    private float factor;
    private bool covered;

    internal WorldScreen(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts, overPicture: true);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += canvas.QueueRedraw;
    }

    // Something else is written in its place.
    internal void Cover(bool on)
    {
        covered = on;
        canvas.Visible = text != null && !covered;
    }

    internal void Show(WorldText? next)
    {
        canvas.Visible = next != null && !covered;
        if (next == null || Same(next, text) && factor == Look.TextFactor)
        {
            text = next;
            return;
        }
        (text, factor) = (next, Look.TextFactor);
        canvas.QueueRedraw();
    }

    // Records compare lists by reference.
    private static bool Same(WorldText a, WorldText? b) => b != null && a.Tabs.SequenceEqual(b.Tabs) && a.Buttons.SequenceEqual(b.Buttons) && a with { Tabs = b.Tabs, Buttons = b.Buttons } == b;

    private void Draw()
    {
        if (text is not { } now) return;
        int tab = Look.TextSize(Look.WorldTab), body = Look.TextSize(Look.Body), size = Look.TitleSize(Look.WorldTitle);
        // The clock and the picture of the controller stand at the right.
        float x = Look.Margin, end = canvas.Size.X - Look.Margin - Paint.Width(fonts.Strong, DayTime.Widest, Look.TextSize(Look.Clock)) - Look.PadGap - Look.PadWidth - Look.TabGap;
        // As many names as fit, the chosen one always among them.
        int first = 0;
        float Needed(int to) => Enumerable.Range(first, to - first + 1).Sum(i => Paint.Width(fonts.Strong, now.Tabs[i], tab) + Look.WorldTabGap) - Look.WorldTabGap;
        while (first < now.Tab && Needed(now.Tab) > (end - x) * .7f) first++;
        for (int i = first; i < now.Tabs.Length; i++)
        {
            float width = Paint.Width(i == now.Tab ? fonts.Strong : fonts.Regular, now.Tabs[i], tab);
            if (x + width > end) break;
            paint.Line(i == now.Tab ? fonts.Strong : fonts.Regular, now.Tabs[i], tab, x, Look.ClockY, i == now.Tab ? Look.White : Look.Dim);
            if (i == now.Tab) canvas.DrawRect(new(x, Look.ClockY + Look.WorldLineGap, width, Look.WorldLine), Look.White);
            x += width + Look.WorldTabGap;
        }
        // One word is made smaller and never broken: "Emul-ation" is no name.
        float Wide(string one) => Paint.Width(fonts.Heading, one, size);
        var (lines, scale) = now.Title.Contains(' ') ? Look.FitTitle(now.Title, Look.TitleWidth, Wide) : ([now.Title], Look.FitScale(Wide(now.Title), Look.TitleWidth));
        float step = size * Look.Leading, height = lines.Length * step * scale, line = body * Look.BodyLeading, button = Look.ButtonSize(Look.TextFactor);
        // In very large text two buttons beside each other leave no room for the name of the game. Then they stand below each other.
        float beside = now.Buttons.Length < 2 ? 0 : Paint.Width(fonts.Strong, now.Buttons[1], Look.TextSize(Look.Button)) + Look.PaddingLeft + Look.PaddingRight + Look.ChoiceGap + 2 * (Look.RingGap + Look.RingWidth);
        float room = Look.TitleWidth - Look.PaddingLeft - Look.PaddingRight - Look.TriangleWidth - Look.TriangleGap;
        bool below = beside > 0 && room - beside < Look.WorldButtonLeast * Look.TextFactor;
        if (!below) room -= beside;
        else button = 2 * button + Look.ChoiceGap;
        float foot = now.Foot == "" ? 0 : Look.PlayGap + line;
        float y = (canvas.Size.Y - height - Look.MessageGap - line - Look.PlayGap - button - foot) / 2;
        canvas.DrawSetTransform(new(Look.Margin + Look.TitleIndent, y), 0, Vector2.One * scale);
        for (int i = 0; i < lines.Length; i++) paint.Line(fonts.Heading, lines[i], size, 0, step * (i + .5f), Look.Text);
        canvas.DrawSetTransform(Vector2.Zero);
        y += height + Look.MessageGap;
        paint.Line(fonts.Regular, now.Line, body, Look.Margin, y + line / 2, Look.Dim);
        y += line + Look.PlayGap;
        x = Look.Margin;
        for (int i = 0; i < now.Buttons.Length; i++)
        {
            // A long title is cut, or the second button would lie on the object.
            var label = i == 0 && now.Buttons.Length > 1 ? Look.Shorten(now.Buttons[i], room, one => Paint.Width(fonts.Strong, one, Look.TextSize(Look.Button))) : now.Buttons[i];
            float right = paint.Button(label, x, below ? y + i * (Look.ButtonSize(Look.TextFactor) + Look.ChoiceGap) : y, i == now.Button, now.Plays && i == 0, ringed: now.Buttons.Length > 1);
            if (!below) x = right + Look.ChoiceGap;
        }
        if (now.Foot == "") return;
        y += button + Look.PlayGap + line / 2;
        x = paint.Line(fonts.Regular, Look.Shorten(now.Foot, Look.TitleWidth, one => Paint.Width(fonts.Regular, one, body)), body, Look.Margin, y, Look.Dim);
        if (now.FootName != "") paint.Line(fonts.Strong, Look.Shorten(now.FootName, Look.TitleWidth - (x - Look.Margin), one => Paint.Width(fonts.Strong, one, body)), body, x, y, Look.White);
    }
}
