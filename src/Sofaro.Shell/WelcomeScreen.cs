using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// The first pages in the look of the main menu: how far it is at the top, a large word, a few rows and a sentence, and beside them an object in
// the light of the room.
internal sealed class WelcomeScreen
{
    private readonly Control canvas = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private SettingsView? shown;
    private float factor;

    internal WelcomeScreen(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts, overPicture: true);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += canvas.QueueRedraw;
    }

    // Can be called in every frame. Null closes it.
    internal void Show(SettingsView? view)
    {
        if (ReferenceEquals(shown, view) && factor == Look.TextFactor) return;
        (shown, factor) = (view, Look.TextFactor);
        canvas.Visible = view != null;
        canvas.QueueRedraw();
    }

    private void Draw()
    {
        if (shown is not { } view) return;
        int body = Look.TextSize(Look.DetailsBody), size = Look.TitleSize(Look.DetailsTitle);
        Steps(view);
        string[] Wrapped(SettingsLine line, int pixels) => Look.Wrap(line.Help, Look.WelcomeWidth, text => Paint.Width(fonts.Regular, text, pixels));
        // The sentence below has room for the longest one, so nothing jumps when another row is selected.
        int Most(float at) => view.Lines.Max(line => Wrapped(line, Look.TextSize(Look.DetailsBody, at)).Length);
        float help = Look.WelcomeHelp(view.Lines.Length, Most, size, canvas.Size.Y, factor);
        int small = Look.TextSize(Look.DetailsBody, help);
        var place = Look.PlaceWelcome(view.Lines.Length, Most(help), size, canvas.Size.Y, factor, help);
        float scale = Look.FitScale(Paint.Width(fonts.Heading, view.Heading, size), Look.WelcomeWidth);
        canvas.DrawSetTransform(new(Look.Margin + Look.DetailsIndent, place.Title), 0, Vector2.One * scale);
        paint.Line(fonts.Heading, view.Heading, size, 0, size / 2f, Look.Text);
        canvas.DrawSetTransform(Vector2.Zero);
        int first = Look.FirstRow(view.Selected, view.Lines.Length, place.Visible);
        for (int i = 0; i < place.Visible; i++)
            Row(view.Lines[first + i], place.Rows + i * (place.Row + Look.WelcomeGap), place.Row, first + i == view.Selected, body);
        // More rows than fit: arrows beside them say where they are, as in the menu.
        float beside = Look.Margin + Look.WelcomeWidth + Look.ChevronGap, step = place.Row + Look.WelcomeGap;
        if (first > 0) paint.More(new(beside, place.Rows + Look.ChevronHeight), -1);
        if (first + place.Visible < view.Lines.Length) paint.More(new(beside, place.Rows + place.Visible * step - Look.WelcomeGap - Look.ChevronHeight), 1);
        var text = Wrapped(view.Lines[view.Selected], small);
        float line = Look.SettingsLine(help);
        for (int i = 0; i < text.Length; i++) paint.Line(fonts.Regular, text[i], small, Look.Margin, place.Help + (i + .5f) * line, Look.Dim);
    }

    // How far it is: one stroke for each step, and the number for everybody who does not want to count.
    private void Steps(SettingsView view)
    {
        if (view.Groups.Length < 2) return;
        float x = Look.Margin;
        for (int i = 0; i < view.Groups.Length; i++, x += Look.WelcomeStep + Look.WelcomeStepGap)
            canvas.DrawRect(new(x, Look.ClockY - Look.WelcomeStepWidth / 2f, Look.WelcomeStep, Look.WelcomeStepWidth), i <= view.Group ? Look.White : Look.Faded(Look.White, .28f));
        paint.Line(fonts.Regular, $"{view.Group + 1} of {view.Groups.Length}", Look.TextSize(Look.Hints), x + Look.WelcomeStepGap, Look.ClockY, Look.Dim);
    }

    private void Row(SettingsLine row, float top, float height, bool current, int body)
    {
        var box = new Rect2(Look.Margin, top, Look.WelcomeWidth, height);
        if (current) paint.Chosen(box.Grow(Look.RingWidth));
        float centre = top + height / 2, right = box.End.X - Look.WelcomePadding, whole = Look.WelcomeWidth - 2 * Look.WelcomePadding;
        bool changes = current && (row.Less || row.More);
        float chevron = Look.ChevronWidth + Look.ChevronGap;
        float value = row.Value == "" ? 0 : Math.Min(whole / 2, Paint.Width(fonts.Strong, row.Value, body));
        var name = Look.Shorten(row.Name, whole - value - Look.DetailsColumnGap - (changes ? 2 * chevron : row.Opens ? chevron : 0), text => Paint.Width(fonts.Strong, text, body));
        paint.Line(fonts.Strong, name, body, Look.Margin + Look.WelcomePadding, centre, Look.Text, plain: current);
        if (changes) right = paint.Chevron(right - Look.ChevronWidth, centre, 1, row.More) - Look.ChevronGap;
        if (row.Value != "")
        {
            var text = Look.Shorten(row.Value, whole / 2, one => Paint.Width(fonts.Strong, one, body));
            float left = right - Paint.Width(fonts.Strong, text, body);
            paint.Line(fonts.Strong, text, body, left, centre, current ? Look.White : Look.Value, plain: current);
            if (changes) paint.Chevron(left - chevron, centre, -1, row.Less);
        }
        else if (current && row.Opens) paint.Chevron(right - Look.ChevronWidth, centre, 1, true);
    }
}
