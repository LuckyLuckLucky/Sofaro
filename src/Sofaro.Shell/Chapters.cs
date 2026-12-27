using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// Paints one chapter of a game, on the left like all words. The case on the right belongs to CaseRow and stays as it is.
internal sealed class Chapters
{
    private const int Top = 170, BigGap = 14, PartGap = 26, RowsGap = 24, BarsHeight = 120;
    private const int IconRow = 74, Icon = 54, Across = 4, CoverGap = 22;
    private readonly AchievementIcons pictures = new(300); // Of achievements, and the covers of games like it.
    private readonly Control canvas = new() { Visible = false };
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private (GameChapter? Chapter, string Title, int At, int Of, int Pick)? shown;
    private float factor;
    private Func<Achievement, string?> icon = _ => null; // Its file, when it is here.
    private Func<string, string?> cover = _ => null; // By the id of a game.

    internal Chapters(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts, overPicture: true);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += canvas.QueueRedraw;
    }

    // Can be called in every frame. Null closes it. With "of" there is still the arrow that says that more comes below the first view.
    internal void Show(GameChapter? chapter, string title = "", int at = 0, int of = 0, int pick = 0, Func<Achievement, string?>? icon = null, Func<string, string?>? cover = null)
    {
        (this.icon, this.cover) = (icon ?? this.icon, cover ?? this.cover);
        // Only of the chapter that is open. The first view keeps none of them in memory.
        if (chapter == null)
        {
            if (shown?.Chapter != null) pictures.Free();
        }
        else
        {
            pictures.Want(chapter.Earned.Select(this.icon).Concat(chapter.Games.Select(one => this.cover(one.Id))));
            if (pictures.Tick()) canvas.QueueRedraw();
        }
        var next = chapter == null && of == 0 ? null : ((GameChapter?, string, int, int, int)?)(chapter, title, at, of, pick);
        if (next == shown && factor == Look.TextFactor) return;
        (shown, factor) = (next, Look.TextFactor);
        canvas.Visible = shown != null;
        canvas.QueueRedraw();
    }

    private void Draw()
    {
        if (shown is not var (chapter, title, number, of, pick)) return;
        int body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue), head = Look.TitleSize(Look.DetailsTitle);
        float line = Look.DetailsLine(factor), limit = canvas.Size.Y - Look.DetailsHintSpace, width = Look.DetailsWidth;
        if (chapter == null)
        {
            paint.More(new(Look.Margin + width + 60, limit - 20), 1);
            return;
        }
        paint.Back(title.ReplaceLineEndings(" "));

        // Large text begins higher, so that something fits below.
        float y = Math.Min(Top + (canvas.Size.Y - Look.BaseHeight) / 2, Look.DetailsHeaderEnd + (limit - Look.DetailsHeaderEnd) * .12f);
        // Where one is, and that it goes on.
        paint.Line(fonts.Regular, $"{number + 1} / {of}", small, Look.Margin, y, Look.Muted);
        y += line * .8f;
        Heading(chapter.Heading, head * .62f, ref y);
        if (chapter.Big is { } big)
        {
            y += BigGap;
            Heading(big, head, ref y);
        }
        if (chapter.Under is { } under)
        {
            y += BigGap;
            // The rows below it are worth more than the end of a long text. The first view opens the whole one.
            float rows = Math.Min(chapter.Rows.Length, 4) * Look.DetailsRowSize(factor) + (chapter.Rows.Length > 0 ? RowsGap : 0);
            // The notes of an update are a list, each point on a line of its own.
            string[] all = [.. under.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).SelectMany(part => Look.Lines(part, width, text => Paint.Width(fonts.Regular, text, body)))];
            int most = Math.Clamp((int)((limit - y - rows) / line), 1, all.Length);
            for (int i = 0; i < most; i++, y += line)
                paint.Line(fonts.Regular, i + 1 == most && most < all.Length ? Fit(all[i] + " " + all[i + 1], fonts.Regular, body, width) : all[i], body, Look.Margin, y + line / 2, Look.Dim);
        }
        if (chapter.Part is { } part && y + PartGap + Look.RingWidth < limit)
        {
            y += PartGap;
            canvas.DrawRect(new(Look.Margin, y, width, Look.RingWidth * 2), Look.SideTrack);
            canvas.DrawRect(new(Look.Margin, y, Math.Max(part > 0 ? Look.RingWidth * 2 : 0, width * part), Look.RingWidth * 2), Look.White);
            y += Look.RingWidth * 2;
        }
        if (chapter.Bars.Length > 0 && y + PartGap + BarsHeight + line < limit)
        {
            y += PartGap;
            Bars(chapter.Bars, y, width, small);
            y += BarsHeight + line;
        }
        y += RowsGap;
        int row = Look.DetailsRowSize(factor);
        for (int i = 0; i < chapter.Rows.Length && y + row <= limit; i++, y += row)
        {
            var (label, value) = chapter.Rows[i];
            float end = paint.Line(fonts.Strong, label, body, Look.Margin, y + row / 2f, Look.Text);
            var text = Fit(value.ReplaceLineEndings(" "), fonts.Regular, small, Look.Margin + width - end - Look.DetailsColumnGap);
            paint.Line(fonts.Regular, text, small, Look.Margin + width - Paint.Width(fonts.Regular, text, small), y + row / 2f, Look.Value);
            if (i + 1 < chapter.Rows.Length && y + 2 * row <= limit) canvas.DrawLine(new(Look.Margin, y + row), new(Look.Margin + width, y + row), Look.Divider, 1);
        }
        if (chapter.Earned.Length > 0) Earned(chapter.Earned, y, width, limit, body, small);
        if (chapter.Games.Length > 0) Games(chapter.Games, pick, y, width, limit, body);
        if (number + 1 < of) paint.More(new(Look.Margin + width + 60, limit - 20), 1);
        paint.More(new(Look.Margin + width + 60, Look.DetailsHeaderEnd + 40), -1);
    }

    // Two lines would be too many for a look: the name, and when it was earned. The whole list is one press away.
    private void Earned(Achievement[] some, float y, float width, float limit, int body, int small)
    {
        float high = Math.Max(IconRow, body * 1.9f);
        foreach (var one in some)
        {
            if (y + high > limit) return;
            var box = new Rect2(Look.Margin, y + (high - Icon) / 2, Icon, Icon);
            if (pictures.Of(icon(one)) is { } picture) canvas.DrawTextureRect(picture, box, false, one.Unlocked ? Look.White : Look.Faded(Look.White, .45f));
            else canvas.DrawRect(box, Look.SideTrack);
            var value = one.Unlocked ? one.UnlockedAt is { } at ? at.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) : Say.It("Earned")
                : one.Progress is { Goal: > 0 } bar ? $"{Math.Min(99, (int)(100 * bar.Value / bar.Goal))} %" : Say.It("Still to come");
            float left = Look.Margin + Icon + 20, right = Look.Margin + width - Paint.Width(fonts.Regular, value, small);
            paint.Line(fonts.Strong, Fit(one.Title, fonts.Strong, body, right - left - Look.DetailsColumnGap), body, left, y + high / 2, one.Unlocked ? Look.Text : Look.Dim);
            paint.Line(fonts.Regular, value, small, right, y + high / 2, one.Unlocked ? Look.Value : Look.Muted);
            y += high;
        }
    }

    // Covers in two rows, and below them the name of the chosen one. A game without a cover shows its name in the place of it.
    private void Games((string Id, string Title)[] games, int pick, float y, float width, float limit, int body)
    {
        float wide = (width - (Across - 1) * CoverGap) / Across, name = body * 1.8f;
        int rows = (games.Length + Across - 1) / Across;
        float high = Math.Min(wide * 1.45f, (limit - y - name - (rows - 1) * CoverGap) / rows);
        if (high < body * 2) { rows = 1; high = Math.Min(wide * 1.45f, limit - y - name); } // Very large letters leave room for one row, that of the chosen one.
        int first = rows == 1 ? pick / Across * Across : 0;
        for (int i = first; i < Math.Min(games.Length, first + rows * Across); i++)
        {
            var box = new Rect2(Look.Margin + (i - first) % Across * (wide + CoverGap), y + (i - first) / Across * (high + CoverGap), wide, high);
            if (pictures.Of(cover(games[i].Id)) is { } picture)
            {
                // Whole, and all of them stand on one line. Covers of old consoles are wider than high.
                float scale = Math.Min(box.Size.X / picture.GetWidth(), box.Size.Y / picture.GetHeight());
                var size = new Vector2(picture.GetWidth(), picture.GetHeight()) * scale;
                box = new(new(box.Position.X + (box.Size.X - size.X) / 2, box.End.Y - size.Y), size);
                canvas.DrawTextureRect(picture, box, false, i == pick ? Look.White : Look.Faded(Look.White, .72f));
            }
            else
            {
                canvas.DrawRect(box, Look.SideTrack);
                int pixels = Math.Max(14, body * 3 / 4);
                string[] lines = [.. Look.Lines(games[i].Title, box.Size.X - 16, text => Paint.Width(fonts.Regular, text, pixels))];
                for (int n = 0; n < Math.Min(lines.Length, (int)(box.Size.Y / (pixels * 1.3f))); n++)
                    paint.Line(fonts.Regular, Fit(lines[n], fonts.Regular, pixels, box.Size.X - 16), pixels, box.Position.X + 8, box.Position.Y + (n + 1) * pixels * 1.3f, Look.Dim);
            }
            if (i == pick) canvas.DrawStyleBox(Frame(), box.Grow(Look.RingGap + Look.RingWidth));
        }
        paint.Line(fonts.Strong, Fit(games[pick].Title, fonts.Strong, body, width), body, Look.Margin, y + rows * high + (rows - 1) * CoverGap + name * .7f, Look.Text);
    }

    private StyleBoxFlat? frame;
    private StyleBoxFlat Frame()
    {
        if (frame == null)
        {
            frame = new() { DrawCenter = false, BorderColor = Look.White };
            frame.SetCornerRadiusAll(Look.RingWidth);
            frame.SetBorderWidthAll(Look.RingWidth);
        }
        return Look.Framed(frame, filled: false);
    }

    internal void End() => pictures.End();

    // A long name of a number gets smaller letters and no second line.
    private void Heading(string text, float pixels, ref float y)
    {
        int size = (int)pixels;
        while (size > Look.TextSize(Look.DetailsBody) && Paint.Width(fonts.Heading, text, size) > Look.DetailsWidth) size--;
        paint.Line(fonts.Heading, text, size, Look.Margin + Look.DetailsIndent, y + size * .5f, Look.Text);
        y += size;
    }

    private void Bars((string Label, float Part)[] bars, float top, float width, int small)
    {
        float step = width / bars.Length, wide = step * .62f, floor = top + BarsHeight;
        int pixels = Math.Max(Look.TextSize(Look.Hints) * 3 / 4, 14);
        for (int i = 0; i < bars.Length; i++)
        {
            var (label, part) = bars[i];
            float left = Look.Margin + i * step;
            canvas.DrawRect(new(left, floor - 2, wide, 2), Look.SideTrack);
            // A few minutes are seen too.
            if (part > 0) canvas.DrawRect(new(left, floor - Math.Max(4, BarsHeight * part), wide, Math.Max(4, BarsHeight * part)), Look.White);
            if (step >= Paint.Width(fonts.Regular, label, pixels) || i % 2 == 1) paint.Line(fonts.Regular, label, pixels, left + (wide - Paint.Width(fonts.Regular, label, pixels)) / 2, floor + small * .8f, Look.Muted);
        }
    }

    private static string Fit(string text, Font font, int pixels, float available) => Look.Shorten(text, available, t => Paint.Width(font, t, pixels));
}
