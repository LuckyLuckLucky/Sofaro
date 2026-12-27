using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// Draws what SettingsMenu decides. Clock and hints are the same on every screen and are drawn there.
internal sealed class SettingsScreen
{
    private const float Cycle = 1.4f, SampleWidth = 44, SampleHeight = 62, SampleTravel = 190;
    private readonly Control canvas = new() { Visible = false };
    private readonly Look.Fonts fonts;
    private readonly Paint paint, onRoom; // The second one for what stands beside the rows, over the light.
    private readonly HintPaint hints;
    private readonly StyleBoxFlat selected = Selected(), sample = Sample();
    private RichTextLabel? licences;
    private SettingsView? shown;
    private bool beside; // Something stands to the right of the rows.
    private int RowsLeft => Look.RowsLeft(beside);
    private int RowsWidth => Look.RowsWidth(beside);
    private Hint pad;
    private float seconds;

    internal SettingsScreen(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        (paint, onRoom) = (new(canvas, fonts), new(canvas, fonts, overPicture: true));
        hints = new(canvas, fonts, onRoom);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += canvas.QueueRedraw;
    }

    // What lies under the first pages, in a word. They call it Home by themselves.
    internal string Behind { private get; set; } = "Home";

    // Can be called in every frame. Null closes the screen. Pad is the controller used last.
    internal void Show(SettingsView? view, Hint pad = Hint.Neutral, bool beside = false)
    {
        if (ReferenceEquals(shown, view) && this.pad == pad && this.beside == beside) return;
        this.beside = beside;
        if (view?.Preview != shown?.Preview) seconds = 0;
        shown = view;
        this.pad = pad;
        canvas.Visible = view != null;
        if (view?.Licences == true) OpenLicences();
        else if (licences != null)
        {
            licences.QueueFree();
            licences = null;
        }
        canvas.QueueRedraw();
    }

    // Only the preview of Reduced motion moves.
    internal void Tick(float delta)
    {
        if (shown is not { Licences: false, Preview: SettingsPreview.Motion }) return;
        seconds = (seconds + delta) % (2 * Cycle);
        canvas.QueueRedraw();
    }

    internal void Scroll(int lines)
    {
        if (licences?.GetVScrollBar() is { } bar) bar.Value += lines * Look.SettingsLine(Look.TextFactor);
    }

    private void OpenLicences()
    {
        if (licences != null) return;
        // The text has thousands of lines. The label lays it out on a thread and draws only what is visible.
        licences = new()
        {
            Threaded = true,
            Text = LicenceText.Build(),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            FocusMode = Control.FocusModeEnum.None
        };
        licences.AddThemeFontOverride("normal_font", fonts.Regular);
        licences.AddThemeFontSizeOverride("normal_font_size", Look.TextSize(Look.DetailsValue));
        licences.AddThemeColorOverride("default_color", Look.Dim);
        canvas.AddChild(licences);
        licences.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        licences.OffsetLeft = Look.Margin;
        licences.OffsetRight = -Look.Margin;
        licences.OffsetTop = Look.DetailsHeaderEnd + Look.SettingsHelpTop;
        licences.OffsetBottom = -Look.DetailsHintSpace;
    }

    private void Draw()
    {
        if (shown is not { } view) return;
        if (view.Licences) canvas.DrawRect(new(Vector2.Zero, canvas.Size), Look.Black);
        else paint.Room(beside);
        // Behind the very first page there is nothing.
        if (view.Licences || view.Back != "") paint.Back(view.Licences ? "About" : view.Back == "Home" ? Behind : view.Back);
        if (view.Licences) return;

        float factor = Look.TextFactor;
        int body = Look.TextSize(Look.DetailsBody);
        var helps = view.Lines.Select(line => Help(line, body)).ToArray();
        float line = Look.SettingsLine(factor), alone = view.Lines.Max(l => Wrapped(l.Help, false, body).Length) * line;
        float below = view.Lines.Zip(helps, (l, help) => Math.Max(help.Length * line, l.Preview is SettingsPreview.None or SettingsPreview.Intro || beside ? 0 : Look.PreviewHeight)).Max();
        var place = Look.PlaceSettings(view.Lines.Length, below, alone, canvas.Size.Y, factor);

        int title = Look.Grown(Look.SettingsTitle, 16, factor);
        paint.Line(fonts.Heading, view.Heading, title, Look.Margin + Look.DetailsIndent, place.Title + title / 2f, Look.Text);
        paint.Groups(view.Groups, view.Group, place.Rows, RowsLeft);

        int first = Look.FirstRow(view.Selected, view.Lines.Length, place.Visible);
        for (int i = 0; i < place.Visible; i++)
            Row(view.Lines[first + i], place.Rows + i * (place.Row + Look.SettingsRowGap), place.Row, first + i == view.Selected, body);

        // More rows than fit: arrows beside them say where they are, as in the menu.
        float arrows = RowsLeft + RowsWidth + Look.ChevronGap;
        if (first > 0) onRoom.More(new(arrows, place.Rows + Look.ChevronHeight), -1);
        if (first + place.Visible < view.Lines.Length) onRoom.More(new(arrows, place.Rows + place.Visible * (place.Row + Look.SettingsRowGap) - Look.SettingsRowGap - Look.ChevronHeight), 1);

        var chosen = view.Lines[view.Selected];
        float left = RowsLeft + Look.SettingsPadding, right = RowsLeft + RowsWidth - Look.SettingsPadding;
        var text = place.Preview ? helps[view.Selected] : Wrapped(chosen.Help, false, body);
        for (int i = 0; i < text.Length; i++) paint.Line(fonts.Regular, text[i], body, left, place.Help + (i + .5f) * line, Look.Dim);
        if (place.Preview)
        {
            float divider = place.Help - Look.SettingsHelpTop;
            canvas.DrawLine(new(left, divider), new(right, divider), Look.Divider, 1);
        }
        else if (!beside) return;
        // Beside the rows there is room over the object.
        float centre = beside ? place.Rows + Look.PreviewHeight / 2f : place.Help + below / 2;
        if (beside) right = Look.SettingsLeft + Look.SettingsWidth;
        switch (view.Preview)
        {
            case SettingsPreview.TextSize: Sizes(view.Settings, right, centre); break;
            case SettingsPreview.Motion: Motion(view.Settings, right, centre); break;
            case SettingsPreview.Buttons: Buttons(view.Settings, right, centre); break;
            case SettingsPreview.Bars when view.Bars is { } bars: Bars(bars, right, place.Help, body); break;
        }
    }

    private string[] Help(SettingsLine line, int body) => Wrapped(line.Help, line.Preview is not (SettingsPreview.None or SettingsPreview.Intro) && !beside, body);

    private string[] Wrapped(string text, bool narrow, int body) => Look.Wrap(text,
        narrow ? Look.SettingsHelpWidth : RowsWidth - 2 * Look.SettingsPadding, t => Paint.Width(fonts.Regular, t, body));

    private void Row(SettingsLine row, float top, float height, bool current, int body)
    {
        var box = new Rect2(RowsLeft, top, RowsWidth, height);
        if (current) canvas.DrawStyleBox(Look.Framed(selected), box.Grow(Look.RingWidth));
        float centre = top + height / 2, right = box.End.X - Look.SettingsPadding;
        // A title can be long. The value keeps its room, up to half of the row.
        float whole = RowsWidth - 2 * Look.SettingsPadding, needed = row.Value == "" ? 0 : Math.Min(whole / 2, Paint.Width(fonts.Strong, row.Value, body)) + Look.DetailsColumnGap;
        var name = Look.Shorten(row.Name, whole - needed - 2 * (Look.ChevronWidth + Look.ChevronGap), t => Paint.Width(fonts.Strong, t, body));
        float end = paint.Line(fonts.Strong, name, body, RowsLeft + Look.SettingsPadding, centre, Look.Text);
        // A dot after the name: the player set this value.
        if (row.Own) canvas.DrawCircle(new(end + Look.SideText / 2f, centre), Look.OwnDot, Look.Muted, true, -1, true);
        bool changes = row.Less || row.More;
        if (current && changes) right = paint.Chevron(right - Look.ChevronWidth, centre, 1, row.More) - Look.ChevronGap;
        var font = current ? fonts.Strong : fonts.Regular;
        float room = right - end - Look.DetailsColumnGap - (current && changes ? Look.ChevronWidth + Look.ChevronGap : 0);
        var value = Look.ShortenValue(row.Value, room, t => Paint.Width(font, t, body));
        float left = right - Paint.Width(font, value, body);
        paint.Line(font, value, body, left, centre, current ? Look.White : Look.Value);
        if (current && changes) paint.Chevron(left - Look.ChevronGap - Look.ChevronWidth, centre, -1, row.Less);
        if (current && row.Opens && value == "") paint.Chevron(right - Look.ChevronWidth, centre, 1, true);
    }

    // The three sizes as they really are, whatever is set now.
    private void Sizes(Settings settings, float right, float centre)
    {
        foreach (var (name, factor) in Enumerable.Reverse(SettingsMenu.TextSizes))
        {
            int pixels = Look.TextSize(Look.Body, factor);
            right -= Paint.Width(fonts.Strong, name, pixels);
            onRoom.Line(fonts.Strong, name, pixels, right, centre, factor == settings.TextFactor ? Look.White : Look.Muted);
            right -= Look.PreviewGap;
        }
    }

    private void Motion(Settings settings, float right, float centre)
    {
        float t = settings.ReducedMotion ? 1 : Math.Min(1, seconds % Cycle / Look.MotionSeconds);
        t = t * t * (3 - 2 * t);
        if (seconds >= Cycle) t = 1 - t;
        float left = right - SampleTravel - SampleWidth;
        canvas.DrawStyleBox(sample, new(left + SampleTravel * t, centre - SampleHeight / 2, SampleWidth, SampleHeight));
    }

    private void Buttons(Settings settings, float right, float centre)
    {
        // The chosen symbols, even if the keyboard was used last.
        var hint = Keys.Shown(settings.Symbols, settings.Symbols == ButtonSymbols.Automatic ? pad : Hint.Neutral);
        (HintKey, string)[] all = [(HintKey.Accept, "Confirm"), (HintKey.Back, "Back"), (HintKey.Search, "Search"), (HintKey.Details, "Details")];
        float column = (Look.SettingsWidth - 2 * Look.SettingsPadding - Look.SettingsHelpWidth - Look.SettingsHelpGap) / 2f;
        for (int i = 0; i < all.Length; i++)
            hints.Draw(all[i].Item1, all[i].Item2, right - column * (2 - i % 2), centre + (i / 2 - .5f) * Look.PreviewHeight / 2,
                hint, settings.Pad);
    }

    // On the right, beside the text. The one with the most fills the height.
    private void Bars((string Label, float Part)[] bars, float right, float top, int body)
    {
        int pixels = Math.Max(Look.TextSize(Look.Hints), body * 3 / 4);
        float width = Look.SettingsWidth - 2 * Look.SettingsPadding - Look.SettingsHelpWidth - Look.SettingsHelpGap, step = width / bars.Length;
        float floor = top + Look.PreviewHeight - pixels * 1.5f, high = floor - top;
        for (int i = 0; i < bars.Length; i++)
        {
            var (label, part) = bars[i];
            float left = right - width + i * step, wide = Math.Max(2, step * .62f);
            canvas.DrawRect(new(left + (step - wide) / 2, floor - 2, wide, 2), Look.SideTrack);
            // A few minutes are seen too.
            if (part > 0) canvas.DrawRect(new(left + (step - wide) / 2, floor - Math.Max(4, high * part), wide, Math.Max(4, high * part)), Look.White);
            if (label != "" && (step >= Paint.Width(fonts.Regular, label, pixels) || bars.Length > 12))
                paint.Line(fonts.Regular, label, pixels, left + (step - Paint.Width(fonts.Regular, label, pixels)) / 2, floor + pixels, Look.Muted);
        }
    }

    private static StyleBoxFlat Selected()
    {
        var box = new StyleBoxFlat { BorderColor = Look.White };
        box.SetCornerRadiusAll(Look.Radius + Look.RingWidth);
        box.SetBorderWidthAll(Look.RingWidth);
        return Look.Framed(box); // Never the grey of Godot, even when somebody forgets it while drawing.
    }

    private static StyleBoxFlat Sample()
    {
        var box = new StyleBoxFlat { BgColor = Look.Muted };
        box.SetCornerRadiusAll(Look.SideLine);
        return box;
    }
}
