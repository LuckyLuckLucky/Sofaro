using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

internal sealed record PadsView(PadNow[] Pads, string?[] Batteries, Hint[] Symbols, float Held, int? Alone);

// Draws every controller with what is pressed on it right now.
internal sealed class PadScreen
{
    private readonly Control canvas = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private readonly HintPaint symbols;
    private readonly StyleBoxFlat card = new() { BgColor = Look.KeyFill };
    private PadsView? view;

    internal PadScreen(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts);
        symbols = new(canvas, fonts, paint);
        card.SetCornerRadiusAll(Look.Radius);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
    }

    internal void Show(PadsView? next)
    {
        if (next == null && view == null) return;
        view = next;
        canvas.Visible = next != null;
        canvas.QueueRedraw();
    }

    private void Draw()
    {
        if (view is not { } now) return;
        canvas.DrawRect(new(Vector2.Zero, canvas.Size), Look.Black);
        paint.Back("Settings");
        int title = Look.Grown(Look.SettingsTitle, 0, Look.TextFactor), body = Look.TextSize(Look.DetailsBody);
        float line = Look.PadsTitleTop + title / 2f, right = canvas.Size.X - Look.Margin;
        paint.Line(fonts.Heading, "Test the controller", title, Look.Margin + Look.DetailsIndent, line, Look.Text);
        var closes = now.Alone is { } seconds ? $"Closes in {seconds} s." : "";
        var text = now.Pads.Length == 0 ? $"No controller is connected. {closes}" : closes != "" ? $"No press. {closes}" : now.Pads.Length > Look.PadsMost ? $"And {now.Pads.Length - Look.PadsMost} more" : "";
        paint.Line(fonts.Regular, text, body, right - Paint.Width(fonts.Regular, text, body), line, Look.Dim);
        if (now.Held > 0) canvas.DrawRect(new(Look.Margin, canvas.Size.Y - Look.PadsBottom + Look.PadsGap / 2f, (right - Look.Margin) * now.Held, Look.SideLine), Look.White);

        var places = Look.PlacePads(now.Pads.Length, canvas.Size.X, canvas.Size.Y);
        for (int i = 0; i < places.Length; i++)
        {
            canvas.DrawSetTransform(new(places[i].X, places[i].Y), 0, Vector2.One * places[i].Scale);
            Pad(now.Pads[i], now.Batteries[i], now.Symbols[i]);
        }
        canvas.DrawSetTransform(Vector2.Zero);
    }

    private void Pad(PadNow pad, string? battery, Hint hint)
    {
        const float width = Look.PadCardWidth, padding = Look.SettingsPadding, middle = width / 2;
        bool sony = hint == Hint.PlayStation;
        bool Down(JoyButton button) => (pad.Buttons >> (int)button & 1) != 0;
        canvas.DrawStyleBox(card, new(0, 0, width, Look.PadCardHeight));
        int name = Look.DetailsBody, small = Look.PadSmall;
        float end = width - padding;
        if (battery != null)
        {
            end -= Paint.Width(fonts.Regular, battery, small);
            paint.Line(fonts.Regular, battery, small, end, 38, Look.Dim);
            end -= Look.DetailsColumnGap;
        }
        paint.Line(fonts.Strong, Look.Shorten(pad.Name == "" ? "Controller" : pad.Name, end - padding, t => Paint.Width(fonts.Strong, t, name)), name, padding, 38, Look.Text);

        Trigger(sony ? "L2" : "LT", pad.LeftTrigger, padding, 96);
        Trigger(sony ? "R2" : "RT", pad.RightTrigger, width - padding - Look.PadBarWidth, 96);
        Pill(sony ? "L1" : "LB", padding + Look.PadBarWidth / 2f, 146, Look.PadBarWidth, Down(JoyButton.LeftShoulder));
        Pill(sony ? "R1" : "RB", width - padding - Look.PadBarWidth / 2f, 146, Look.PadBarWidth, Down(JoyButton.RightShoulder));
        Pill(sony ? "Create" : "View", middle - 62, 146, 104, Down(JoyButton.Back));
        Pill(sony ? "Options" : "Menu", middle + 62, 146, 104, Down(JoyButton.Start));
        if (Down(JoyButton.Guide)) Pill(sony ? "PS" : "Guide", middle, 96, 104, true);

        Vector2 cross = new(padding + 62, 262), faces = new(width - padding - 62, 262);
        foreach (var (at, button) in new[] { (Vector2.Up, JoyButton.DpadUp), (Vector2.Down, JoyButton.DpadDown), (Vector2.Left, JoyButton.DpadLeft), (Vector2.Right, JoyButton.DpadRight) })
        {
            var box = new Rect2(cross + at * Look.PadSpread - Vector2.One * Look.PadFace * .8f, Vector2.One * Look.PadFace * 1.6f);
            canvas.DrawRect(box, Down(button) ? Look.White : Look.Muted, Down(button), Down(button) ? -1 : Look.Outline);
        }
        foreach (var (at, button, key) in new[] { (Vector2.Down, JoyButton.A, HintKey.Accept), (Vector2.Right, JoyButton.B, HintKey.Back), (Vector2.Left, JoyButton.X, HintKey.Search), (Vector2.Up, JoyButton.Y, HintKey.Details) })
            symbols.Button(faces + at * Look.PadSpread, key, hint, Down(button));
        Stick(sony ? "L3" : "LS", new(middle - 84, 262), pad.LeftX, pad.LeftY, Down(JoyButton.LeftStick));
        Stick(sony ? "R3" : "RS", new(middle + 84, 262), pad.RightX, pad.RightY, Down(JoyButton.RightStick));
        if (PadTest.Others(pad.Buttons) is { Length: > 0 } others)
        {
            others = Look.Shorten(others, width - 2 * padding, t => Paint.Width(fonts.Strong, t, small));
            paint.Line(fonts.Strong, others, small, middle - Paint.Width(fonts.Strong, others, small) / 2, Look.PadCardHeight - 24, Look.Text);
        }
    }

    private void Pill(string label, float centre, float y, float width, bool down)
    {
        var box = new Rect2(centre - width / 2, y - Look.PadFace, width, Look.PadFace * 2);
        canvas.DrawRect(box, down ? Look.White : Look.Muted, down, down ? -1 : Look.Outline);
        paint.Line(fonts.Strong, label, Look.PadSmall, centre - Paint.Width(fonts.Strong, label, Look.PadSmall) / 2, y, down ? Look.Ink : Look.Text, plain: true);
    }

    private void Trigger(string label, float value, float left, float y)
    {
        canvas.DrawRect(new(left, y, Look.PadBarWidth, Look.PadBar), Look.SideTrack);
        canvas.DrawRect(new(left, y, Look.PadBarWidth * Math.Clamp(value, 0, 1), Look.PadBar), Look.White);
        paint.Line(fonts.Strong, label, Look.PadSmall, left, y - Look.PadBar, Look.Text);
        var number = Number(value);
        paint.Line(fonts.Regular, number, Look.PadSmall, left + Look.PadBarWidth - Paint.Width(fonts.Regular, number, Look.PadSmall), y - Look.PadBar, Look.Dim);
    }

    // The ring half way out is where Sofaro takes a push for a press. A stick that rests outside of it moves by itself.
    private void Stick(string label, Vector2 centre, float x, float y, bool down)
    {
        canvas.DrawCircle(centre, Look.PadStick, Look.Muted, false, Look.Outline, true);
        canvas.DrawCircle(centre, Look.PadStick / 2f, Look.SideTrack, false, 1, true);
        var knob = centre + new Vector2(x, y).LimitLength(1) * (Look.PadStick - Look.PadKnob / 2f);
        canvas.DrawCircle(knob, down ? Look.PadKnob : Look.PadKnob * .7f, down ? Look.White : Look.Text, true, -1, true);
        Middle(label, centre.Y + Look.PadStick + 24, fonts.Strong, Look.Text);
        Middle($"{Number(x)}  {Number(y)}", centre.Y + Look.PadStick + 50, fonts.Regular, Look.Dim);

        void Middle(string text, float at, Font font, Color colour) => paint.Line(font, text, Look.PadSmall, centre.X - Paint.Width(font, text, Look.PadSmall) / 2, at, colour);
    }

    private static string Number(float value) => (Math.Abs(value) < .005f ? 0 : value).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
}
