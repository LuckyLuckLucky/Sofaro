using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// The text side of the details screen. The case on the right belongs to CaseRow; clock and hints
// are the same on every screen and are drawn there.
internal sealed class Details
{
    private const int SmallestLine = 16;
    private readonly Control canvas = new() { Visible = false };
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private GameDetails? shown;
    private string[] title = [];
    private float titleScale, titleFactor, height;
    private Look.DetailsParts? preview;
    private (string Text, float Top, bool Quiet)[]? pages;
    private string[] lines = [];
    private string? about, credit;
    private bool chosen, list;
    private TrailerButton trailer;
    private bool pictures; // The button says what is behind it.
    private int? top;
    private readonly StyleBoxFlat frame = Frame();

    internal Details(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts, overPicture: true);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += Resized;
    }

    internal string? Title => shown?.Title;

    // The stage of a trailer takes the whole screen. The details stay as they are behind it.
    internal bool Covered
    {
        set
        {
            if (covered == value) return;
            covered = value;
            canvas.Visible = shown != null && !covered;
        }
    }
    private bool covered;

    // Something of the description is not on the screen, so it can be opened. Last is the largest first line of the reader.
    internal bool More { get; private set; }
    internal int Last { get; private set; }

    // In place of the title. Waits: neither of them yet, for a moment.
    internal void Logo(Texture2D? picture, bool waits)
    {
        if (logo == picture && this.waits == waits) return;
        (logo, this.waits) = (picture, waits);
        preview = null;
        if (shown != null) preview = Preview(shown);
        canvas.QueueRedraw();
    }
    private Texture2D? logo;
    private bool waits;

    private Vector2 LogoSize
    {
        get
        {
            var (wide, high) = LogoShape.Fit(logo!.GetWidth(), logo.GetHeight(), Look.DetailsWidth, Look.LogoHeight * Look.TitleSize(Look.DetailsTitle));
            return new(wide, high);
        }
    }

    // Can be called in every frame. Null closes the screen. Chosen: the text is selected. List: the row "Achievements" is. Top: it is open from this line on.
    internal void Show(GameDetails? details, bool chosen = false, int? top = null, TrailerButton trailer = TrailerButton.None, bool pictures = false, bool list = false)
    {
        if (shown == details && this.chosen == chosen && this.top == top && this.trailer == trailer && this.pictures == pictures && this.list == list) return;
        (this.trailer, this.pictures, this.list) = (trailer, pictures, list);
        bool open = top != null;
        if (details != null && (shown?.Title != details.Title || titleFactor != Look.TextFactor))
        {
            int pixels = Look.TitleSize(Look.DetailsTitle);
            (title, titleScale) = Look.FitTitle(details.Title.ReplaceLineEndings(" "), Look.DetailsWidth,
                text => Paint.Width(fonts.Heading, text, pixels));
        }
        bool same = shown == details && titleFactor == Look.TextFactor;
        titleFactor = Look.TextFactor;
        (shown, this.chosen, this.top) = (details, chosen, top);
        if (!same) (preview, pages) = (null, null);
        if (details != null)
        {
            preview ??= Preview(details);
            if (open) pages ??= Pages(details);
        }
        canvas.Visible = details != null && !covered;
        canvas.QueueRedraw();
    }

    // The lines that are shown under the button. A reason why the game cannot start is more important than its description.
    private Look.DetailsParts Preview(GameDetails details)
    {
        int body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue);
        float Wide(string text) => Paint.Width(fonts.Regular, text, body);
        about = AboutTexts.Line(details.Console, details.Text?.Released, details.Genre, false, Look.DetailsWidth, text => Paint.Width(fonts.Regular, text, small));
        bool reason = details.Note != null;
        var words = (details.Note ?? details.Text?.Description)?.ReplaceLineEndings(" ");
        string? credit = reason || words == null || details.Text?.Credit is not { } source ? null : "Source: " + source;
        int most = reason ? int.MaxValue : Look.DetailsMostLines;
        // One more tells whether there is more.
        string[] all = words == null ? [] : [.. Look.Lines(words, Look.DetailsWidth, Wide).Take(reason ? most : most + 1)];
        var rows = details.Rows;
        var place = Look.PlaceDetails(logo != null ? LogoSize.Y : title.Length * Look.TitleSize(Look.DetailsTitle) * titleScale, about != null, rows.Length, details.LastSession != null,
            Math.Min(most, all.Length + (credit == null ? 0 : 1)), canvas.Size.Y, Look.TextFactor, details.Length != null, reason);
        int room = credit != null && place.Lines > 1 ? place.Lines - 1 : place.Lines;
        lines = all[..Math.Min(room, all.Length)];
        if (all.Length > room && room > 0) lines[^1] = Look.Shorten(lines[^1] + " " + all[room], Look.DetailsWidth, Wide);
        this.credit = room < place.Lines ? Look.Shorten(credit!, Look.DetailsWidth, Wide) : null;
        More = !reason && words != null && (details.Asks || all.Length > room || credit != null && this.credit == null);
        return place;
    }

    // The whole text with its paragraphs. Each line has its top, counted from the first one.
    private (string Text, float Top, bool Quiet)[] Pages(GameDetails details)
    {
        int body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue);
        float line = Look.DetailsLine(Look.TextFactor), at = 0;
        List<(string, float, bool)> all = [];
        if (AboutTexts.Line(details.Console, details.Text?.Released, details.Genre, true, Look.DetailsWidth, text => Paint.Width(fonts.Regular, text, small)) is { } first)
        {
            all.Add((first, 0, true));
            at = line * 1.5f;
        }
        foreach (var part in (details.Text?.Description ?? "").Split('\n').Select(text => (Text: text, Quiet: false)).Append((Text: details.Text?.Credit is { } source ? "Source: " + source : "", Quiet: true)))
        {
            if (part.Text.Length == 0) continue;
            foreach (var text in Look.Lines(part.Text, Look.DetailsWidth, text => Paint.Width(fonts.Regular, text, body)))
            {
                all.Add((text, at, part.Quiet));
                at += line;
            }
            at += line / 2;
        }
        height = at - line / 2;
        Last = (int)Math.Ceiling(Math.Max(0, height - Room) / line);
        return [.. all];
    }

    private float Room => canvas.Size.Y - Look.DetailsHintSpace - Look.ReaderTop;

    private void Resized()
    {
        if (shown is { } details)
        {
            preview = Preview(details);
            if (pages != null) pages = Pages(details);
        }
        canvas.QueueRedraw();
    }

    private void Draw()
    {
        if (shown == null || preview is not { } place) return;
        if (top is { } from && pages != null)
        {
            Read(from, pages);
            return;
        }
        int size = Look.TitleSize(Look.DetailsTitle), body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue);
        float line = Look.DetailsLine(Look.TextFactor);
        paint.Back(shown.Back);

        if (logo != null) canvas.DrawTextureRect(logo, new(new(Look.Margin, place.Title), LogoSize), false);
        else if (!waits)
        {
            canvas.DrawSetTransform(new(Look.Margin + Look.DetailsIndent, place.Title), 0, Vector2.One * titleScale);
            for (int i = 0; i < title.Length; i++)
                paint.Line(fonts.Heading, title[i], size, 0, (i + .5f) * size, Look.Text);
            canvas.DrawSetTransform(Vector2.Zero);
        }
        if (about != null) paint.Line(fonts.Regular, Fit(fonts.Regular, about, small, Look.DetailsWidth), small, Look.Margin, place.About + Look.DetailsAbout(Look.TextFactor) / 2, Look.Muted);

        // An error text can be long. Smaller letters first, then an ellipsis.
        var message = shown.Line.ReplaceLineEndings(" ");
        int pixels = body;
        while (pixels > SmallestLine && Paint.Width(fonts.Regular, message, pixels) > Look.DetailsWidth) pixels--;
        paint.Line(fonts.Regular, Fit(fonts.Regular, message, pixels, Look.DetailsWidth), pixels, Look.Margin, place.Line + line / 2, Look.Dim);

        switch (shown.Buttons)
        {
            case DetailsButtons.Play or DetailsButtons.Continue or DetailsButtons.Resume:
                bool other = trailer is TrailerButton.Chosen or TrailerButton.Loading;
                float after = paint.Button(shown.Buttons.ToString(), Look.Margin, place.Button, !chosen && !list && !other, play: true, ringed: true) + Look.ChoiceGap + Look.RingGap + Look.RingWidth;
                if (trailer != TrailerButton.None) paint.Button(trailer == TrailerButton.Loading ? "Loading…" : pictures ? "Pictures" : "Trailer", after, place.Button, !chosen && !list && other, ringed: true);
                break;
            case DetailsButtons.KeepWaiting or DetailsButtons.Stop:
                bool stop = shown.Buttons == DetailsButtons.Stop;
                float end = paint.Button("Keep waiting", Look.Margin, place.Button, !stop, ringed: true);
                paint.Button("Stop", end + Look.ChoiceGap + Look.RingGap + Look.RingWidth, place.Button, stop, ringed: true);
                break;
        }

        if (chosen) canvas.DrawStyleBox(Look.Framed(frame), new Rect2(Look.Margin, place.Text, Look.DetailsWidth, place.Lines * line).GrowIndividual(Look.TextFrame, Look.TextFrameTop, Look.TextFrame, Look.TextFrameTop));
        for (int i = 0; i < lines.Length; i++) paint.Line(fonts.Regular, lines[i], body, Look.Margin, place.Text + (i + .5f) * line, Look.Dim);
        if (credit != null) paint.Line(fonts.Regular, credit, small, Look.Margin, place.Text + (lines.Length + .5f) * line, Look.Muted);

        var rows = place.Short ? shown.Rows[1..] : shown.Rows;
        if (place.NoLength) rows = rows[..^1];
        if (place.Alone) rows = [];
        for (int i = 0; i < rows.Length; i++) Row(rows[i], place.Rows + i * Look.DetailsRowSize(Look.TextFactor), i + 1 < rows.Length);
    }

    private void Read(int from, (string Text, float Top, bool Quiet)[] all)
    {
        paint.Back(shown!.Title.ReplaceLineEndings(" "));
        int body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue);
        float line = Look.DetailsLine(Look.TextFactor), hidden = Math.Max(0, height - Room), offset = Math.Min(from * line, hidden);
        // Only whole lines.
        foreach (var (text, at, quiet) in all)
            if (at - offset > -1 && at + line - offset < Room + 1)
                paint.Line(fonts.Regular, text, quiet ? small : body, Look.Margin, Look.ReaderTop + at - offset + line / 2, quiet ? Look.Muted : Look.Dim);
        if (hidden <= 0) return;
        canvas.DrawRect(new(Look.ReaderBar, Look.ReaderTop, Look.ReaderBarWidth, Room), Look.SideTrack);
        canvas.DrawRect(new(Look.ReaderBar, Look.ReaderTop + Room * offset / height, Look.ReaderBarWidth, Room * Room / height), Look.White);
    }

    private void Row((string Label, string Value) row, float top, bool divider)
    {
        int size = Look.TextSize(Look.DetailsValue);
        int height = Look.DetailsRowSize(Look.TextFactor);
        float centre = top + height / 2f, right = Look.Margin + Look.DetailsWidth;
        if (list && row.Label == GameDetails.AchievementsRow)
        {
            canvas.DrawStyleBox(Look.Framed(frame), new Rect2(Look.Margin, top, Look.DetailsWidth, height).GrowIndividual(Look.TextFrame, 0, Look.TextFrame, 0));
            right -= Look.ChevronWidth;
            paint.Ground(new(right - Look.GroundSide, centre - Look.ChevronHeight / 2f - Look.GroundSide, Look.ChevronWidth + 2 * Look.GroundSide, Look.ChevronHeight + 2 * Look.GroundSide));
            paint.Chevron(right, centre, 1, true);
            right -= Look.ChevronGap;
            divider = false;
        }
        float end = paint.Line(fonts.Strong, row.Label, Look.TextSize(Look.DetailsBody), Look.Margin, centre, Look.Text);
        var value = Fit(fonts.Regular, row.Value.ReplaceLineEndings(" "), size, right - end - Look.DetailsColumnGap);
        paint.Line(fonts.Regular, value, size, right - Paint.Width(fonts.Regular, value, size), centre, Look.Value);
        if (divider)
            canvas.DrawLine(new(Look.Margin, top + height), new(right, top + height), Look.Divider, 1);
    }

    private static string Fit(Font font, string text, int pixels, float available) =>
        Look.Shorten(text, available, t => Paint.Width(font, t, pixels));

    private static StyleBoxFlat Frame()
    {
        var box = new StyleBoxFlat { BorderColor = Look.White };
        box.SetCornerRadiusAll(Look.Radius + Look.RingWidth);
        box.SetBorderWidthAll(Look.RingWidth);
        return Look.Framed(box); // Never the grey of Godot, even when somebody forgets it while drawing.
    }
}
