using System.Globalization;
using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// What stands beside the keys: the results of a search, or lines about the text. A new object means something changed.
internal sealed record KeyBoardSide(string Line, (string Title, string Console)[] Results, Func<char, bool>? Leads = null);

// Draws what KeyBoard decides. Clock and hints are the same on every screen and are drawn by Home.
internal sealed class KeyBoardScreen
{
    private readonly Control canvas = new() { Visible = false };
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private readonly StyleBoxFlat key = Box(Look.KeyFill, 0), faint = Box(Look.KeyFaint, 0), chosen = Box(Look.White, 0),
        ring = Box(Look.White, Look.RingWidth), popup = Box(Look.Popup, 0);
    private Texture2D[]? glows;
    private KeyBoardView? shown;
    private KeyBoardSide side = new("", []);

    internal KeyBoardScreen(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += canvas.QueueRedraw;
    }

    // How many results fit beside the keys now.
    internal int Most(KeyBoardView view) => Look.PlaceKeys(view.Rows.Length, view.Rows[0].Length, canvas.Size.Y, Look.TextFactor).Most;

    // Can be called in every frame. Null closes it.
    internal void Show(KeyBoardView? view, KeyBoardSide? beside)
    {
        if (ReferenceEquals(shown, view) && (beside == null || ReferenceEquals(side, beside))) return;
        shown = view;
        side = beside ?? side;
        canvas.Visible = view != null;
        canvas.QueueRedraw();
    }

    private void Draw()
    {
        if (shown is not { } view) return;
        canvas.DrawRect(new(Vector2.Zero, canvas.Size), Look.Black);
        glows ??= [.. Look.SettingsGlows.Select(glow => Look.Glowing(glow.Colour))];
        for (int i = 0; i < glows.Length; i++)
        {
            var (_, centre, radius) = Look.SettingsGlows[i];
            canvas.DrawTextureRect(glows[i], new(centre * canvas.Size - radius, radius * 2), false, Look.GlowLeft);
        }
        paint.Back(view.Back);
        float factor = Look.TextFactor;
        var place = Look.PlaceKeys(view.Rows.Length, view.Rows[0].Length, canvas.Size.Y, factor);
        int title = Look.Grown(Look.SettingsTitle, 16, factor);
        paint.Line(fonts.Heading, view.Title, title, Look.Margin + Look.DetailsIndent, place.Title + title / 2f, Look.Text);
        Field(view, new(Look.Margin, place.Field, place.Width, place.FieldHeight));

        int letters = Look.Grown(Look.KeyText, 10, factor);
        float step = place.Key + Look.KeySpace;
        for (int row = 0; row < view.Rows.Length; row++)
            for (int column = 0; column < view.Rows[row].Length; column++)
                Key(view.Rows[row][column], new(Look.Margin + column * step, place.Keys + row * step, place.Key, place.Key), letters,
                    view.Result < 0 && view.Question == null && row == view.Row && column == view.Column);
        if (view.Choices.Length > 0) Choices(view, new(Look.Margin + view.Column * step, place.Keys + view.Row * step), place.Key, letters);

        float left = Look.Margin + place.Width + Look.KeysSide, right = canvas.Size.X - Look.Margin;
        int body = Look.TextSize(Look.DetailsBody);
        if (view.Question != null)
        {
            paint.Line(fonts.Strong, view.Question, body, left, place.Field + place.FieldHeight / 2, Look.Text);
            float end = paint.Button("Keep typing", left, place.Results, !view.Yes, ringed: !view.Yes);
            // Beside each other, or below when large text leaves no room.
            float next = end + Look.KeyGap * 3;
            bool fits = next + Look.PaddingLeft + Paint.Width(fonts.Strong, "Yes, keep the old one", Look.TextSize(Look.Button)) + Look.PaddingRight <= right;
            paint.Button("Yes, keep the old one", fits ? next : left, fits ? place.Results : place.Results + Look.ButtonSize(factor) + 2 * Look.KeyGap, view.Yes, ringed: view.Yes);
            return;
        }
        var lines = Look.Wrap(side.Line, right - left, text => Paint.Width(fonts.Regular, text, body));
        float line = Look.SettingsLine(factor);
        for (int i = 0; i < lines.Length; i++) paint.Line(fonts.Regular, lines[i], body, left, place.Field + place.FieldHeight / 2 + i * line, Look.Dim);
        for (int i = 0; i < Math.Min(side.Results.Length, place.Most); i++)
            Result(side.Results[i], new(left, place.Results + i * place.Result, right - left, place.Result), body, i == view.Result);
    }

    private void Field(KeyBoardView view, Rect2 box)
    {
        canvas.DrawStyleBox(key, box);
        int pixels = Look.Grown(Look.FieldText, 12, Look.TextFactor);
        float centre = box.GetCenter().Y, room = box.Size.X - 2 * Look.FieldPadding - Look.CursorWidth, left = box.Position.X + Look.FieldPadding;
        float Width(string text) => Paint.Width(fonts.Strong, text, pixels);
        // The end of a long text is what is being typed. Whole characters go at the front until the cursor fits.
        int from = 0;
        while (from < view.Cursor && Width(view.Text[from..view.Cursor]) > room) from += StringInfo.GetNextTextElementLength(view.Text, from);
        int to = view.Text.Length;
        while (to > view.Cursor && Width(view.Text[from..to]) > room) to--;
        paint.Line(fonts.Strong, view.Text[from..to], pixels, left, centre, Look.Text);
        float cursor = left + Width(view.Text[from..view.Cursor]) + 1;
        canvas.DrawRect(new(cursor, centre - pixels * .6f, Look.CursorWidth, pixels * 1.2f), Look.White);
        if (view.Full) paint.Line(fonts.Regular, "Full", Look.TextSize(Look.Hints), box.End.X - Look.FieldPadding - Paint.Width(fonts.Regular, "Full", Look.TextSize(Look.Hints)), centre, Look.Muted);
    }

    private void Key(string label, Rect2 box, int pixels, bool current)
    {
        // Grey: no game goes on like this. It can still be selected, so the way to every key stays the same.
        bool leads = label.Length > 1 || side.Leads?.Invoke(label[0]) != false;
        canvas.DrawStyleBox(current ? chosen : leads ? key : faint, box);
        if (current) canvas.DrawStyleBox(Look.Framed(ring, filled: false), box.Grow(Look.RingWidth + 2));
        if (label == KeyBoard.Paste) pixels = Look.TextSize(Look.Symbol);
        paint.Line(fonts.Strong, label, pixels, box.GetCenter().X - Paint.Width(fonts.Strong, label, pixels) / 2, box.GetCenter().Y,
            current ? leads ? Look.Ink : Look.InkFaint : leads ? Look.Text : Look.Faint);
    }

    // Over the held key, and never out of the picture.
    private void Choices(KeyBoardView view, Vector2 from, float size, int pixels)
    {
        float width = view.Choices.Length * (size + Look.KeySpace) + Look.KeySpace, height = size + 2 * Look.KeySpace;
        float x = Math.Min(from.X - Look.KeySpace, canvas.Size.X - Look.Margin - width), y = from.Y - height - Look.VariantRise;
        popup.BgColor = Look.Popup;
        canvas.DrawStyleBox(popup, new(x, y, width, height));
        for (int i = 0; i < view.Choices.Length; i++)
        {
            var box = new Rect2(x + Look.KeySpace + i * (size + Look.KeySpace), y + Look.KeySpace, size, size);
            if (i == view.Choice) canvas.DrawStyleBox(chosen, box);
            paint.Line(fonts.Strong, view.Choices[i], pixels, box.GetCenter().X - Paint.Width(fonts.Strong, view.Choices[i], pixels) / 2, box.GetCenter().Y,
                i == view.Choice ? Look.Ink : Look.Text);
        }
    }

    private void Result((string Title, string Console) game, Rect2 box, int body, bool current)
    {
        float centre = box.GetCenter().Y, inner = current ? Look.SideText : 0;
        if (current)
        {
            canvas.DrawStyleBox(key, box.GrowIndividual(Look.SideText, -3, Look.SideText, -3));
            canvas.DrawStyleBox(Look.Framed(ring, filled: false), box.GrowIndividual(Look.SideText, -3, Look.SideText, -3));
        }
        else canvas.DrawLine(new(box.Position.X, box.End.Y), box.End, Look.Track, 1);
        int small = Look.TextSize(Look.DetailsValue);
        var console = Look.Shorten(Consoles.Shown(game.Console), box.Size.X * .4f, t => Paint.Width(fonts.Regular, t, small));
        float right = box.End.X - Paint.Width(fonts.Regular, console, small);
        paint.Line(fonts.Regular, console, small, right, centre, Look.Muted);
        paint.Line(fonts.Strong, Look.Shorten(game.Title, right - box.Position.X - Look.DetailsColumnGap, t => Paint.Width(fonts.Strong, t, body)), body,
            box.Position.X, centre, current ? Look.White : Look.Text);
    }

    private static StyleBoxFlat Box(Color fill, int border)
    {
        var box = new StyleBoxFlat { BgColor = fill, BorderColor = Look.White, DrawCenter = border == 0 };
        box.SetCornerRadiusAll(border == 0 ? Look.KeyRadius : Look.KeyRadius + Look.RingWidth + 2);
        box.SetBorderWidthAll(border);
        return box;
    }
}
