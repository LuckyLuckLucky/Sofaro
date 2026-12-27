using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// Draws what AchievementMenu decides, with the look of the settings. Clock and hints are the same on every screen and are drawn there.
internal sealed class AchievementScreen
{
    private readonly Control canvas = new() { Visible = false };
    private readonly Look.Fonts fonts;
    private readonly Paint paint;
    private readonly AchievementIcons icons = new();
    private readonly Dictionary<AchievementRow, (string[] Title, string[] Text, float Height)> measured = new(ReferenceEqualityComparer.Instance);
    private Func<Achievement, string?> picture = _ => null;
    private AchievementView? shown;
    private AchievementRow[]? rows; // The ones that measured belongs to.
    private float factor;
    private int first, selected, arrived;

    internal AchievementScreen(Control parent, Look.Fonts fonts)
    {
        this.fonts = fonts;
        paint = new(canvas, fonts);
        parent.AddChild(canvas);
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        canvas.Draw += Draw;
        canvas.Resized += canvas.QueueRedraw;
    }

    // Can be called in every frame. Null closes it. Picture gives the file of one, arrived goes up when there are more of them.
    internal void Show(AchievementView? view, Func<Achievement, string?> picture, int arrived)
    {
        this.picture = picture;
        if (view != null && icons.Tick() || !ReferenceEquals(shown, view) || this.arrived != arrived) canvas.QueueRedraw();
        this.arrived = arrived;
        if (ReferenceEquals(shown, view)) return;
        if (shown == null) first = selected = 0;
        shown = view;
        canvas.Visible = view != null;
        if (view != null) return;
        icons.Free();
        measured.Clear();
        rows = null;
        Near = [];
    }

    // The light of the game lies behind it. Not while the game runs.
    internal bool InRoom { private get; set; }

    internal void End() => icons.End();

    // The ids of what is on the screen, and of what stands right beside it.
    internal string[] Near { get; private set; } = [];

    private void Draw()
    {
        if (shown is not { } view) return;
        if (!ReferenceEquals(rows, view.Rows) || factor != Look.TextFactor) measured.Clear();
        (rows, factor) = (view.Rows, Look.TextFactor);
        int body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue);
        var place = Look.PlaceAchievements(canvas.Size.Y, factor);
        if (InRoom) paint.Room(beside: false);
        else paint.Ground();
        paint.Back(view.Back.ReplaceLineEndings(" "));
        int title = Look.Grown(Look.SettingsTitle, 16, factor);
        float centre = place.Title + title / 2f, end = Look.SettingsLeft + Look.SettingsWidth;
        paint.Line(fonts.Heading, AchievementView.Heading, title, Look.Margin + Look.DetailsIndent, centre, Look.Text);
        paint.Line(fonts.Strong, view.Count, body, end - Look.SettingsPadding - Paint.Width(fonts.Strong, view.Count, body), centre, Look.Text);
        if (view.Rows.Length == 0)
        {
            Notes([AchievementView.Empty, .. view.Notes], Look.SettingsLeft, place.Rows, Look.SettingsWidth, place.End, body);
            return;
        }
        float under = paint.Groups(view.Groups, view.Group, place.Rows);
        Notes(view.Notes, Look.Margin, under + Look.NotesTop, Look.NotesWidth, place.End, small);

        // After a jump the new part begins at the top.
        if (Math.Abs(view.Selected - selected) > 1) first = view.Selected;
        selected = view.Selected;
        first = Look.FirstAchievement(first, view.Selected, view.Rows.Length, place.End - place.Rows, i => Measure(view.Rows[i]).Height);
        float top = place.Rows;
        int at = first;
        for (; at < view.Rows.Length && (top + Measure(view.Rows[at]).Height <= place.End + 1 || at == first); at++)
        {
            Row(view.Rows[at], top, at == view.Selected);
            top += Measure(view.Rows[at]).Height + Look.SettingsRowGap;
        }
        int before = Math.Max(0, first - 4);
        // What is on the screen comes first.
        Achievement[] near = [.. view.Rows[first..at].Concat(view.Rows[at..Math.Min(view.Rows.Length, at + 4)]).Concat(view.Rows[before..first]).Where(row => !row.Covered).Select(row => row.Of)];
        Near = [.. near.Select(one => one.Id)];
        icons.Want(near.Select(picture));
        if (first > 0 || at < view.Rows.Length) Bar(view.Rows.Length, at, place.Rows, place.End);
    }

    private void Bar(int count, int after, float top, float bottom)
    {
        float x = Look.SettingsLeft + Look.SettingsWidth + Look.AchievementGap, high = bottom - top;
        canvas.DrawRect(new(x, top, Look.ReaderBarWidth, high), Look.SideTrack);
        canvas.DrawRect(new(x, top + high * first / count, Look.ReaderBarWidth, high * (after - first) / count), Look.White);
    }

    // They can be long, and nothing of them is cut: they get smaller until all fit.
    private void Notes(string[] notes, float left, float top, float width, float bottom, int pixels)
    {
        while (true)
        {
            float line = pixels * 1.35f, y = top;
            var all = notes.Select(note => Look.Lines(note.ReplaceLineEndings(" "), width, text => Paint.Width(fonts.Regular, text, pixels)).ToArray()).ToArray();
            if (all.Sum(lines => lines.Length + .5f) * line > bottom - top && pixels > Look.SmallestText / 2)
            {
                pixels--;
                continue;
            }
            foreach (var lines in all)
            {
                foreach (var text in lines)
                {
                    paint.Line(fonts.Regular, text, pixels, left, y + line / 2, Look.Dim);
                    y += line;
                }
                y += line / 2;
            }
            return;
        }
    }

    private float Picture => Look.Grown(Look.AchievementPicture, 24, factor);
    private float TextLeft => Look.SettingsLeft + Look.AchievementEdge + Picture + Look.AchievementGap;

    private (string[] Title, string[] Text, float Height) Measure(AchievementRow row)
    {
        if (measured.TryGetValue(row, out var known)) return known;
        int body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue);
        float whole = Look.SettingsLeft + Look.SettingsWidth - Look.SettingsPadding - TextLeft;
        float value = row.Value == "" ? 0 : Paint.Width(fonts.Strong, row.Value, small) + Look.DetailsColumnGap;
        string[] title = [.. Look.Lines(row.Title, whole - value, text => Paint.Width(fonts.Strong, text, body))];
        string[] text = [.. Look.Lines(row.Text, whole, line => Paint.Width(fonts.Regular, line, small))];
        return measured[row] = (title, text, Look.AchievementRow(title.Length, text.Length, factor));
    }

    private void Row(AchievementRow row, float top, bool current)
    {
        var (title, text, height) = Measure(row);
        int body = Look.TextSize(Look.DetailsBody), small = Look.TextSize(Look.DetailsValue);
        float line = Look.SettingsLine(factor), under = Look.AchievementLine(factor);
        if (current) paint.Chosen(new Rect2(Look.SettingsLeft, top, Look.SettingsWidth, height).Grow(Look.RingWidth));
        var box = new Rect2(Look.SettingsLeft + Look.AchievementEdge, top + Look.AchievementEdge, Picture, Picture);
        if (!row.Covered && icons.Of(picture(row.Of)) is { } icon)
        {
            var size = icon.GetSize();
            var fits = size * (Picture / Math.Max(size.X, size.Y));
            canvas.DrawTextureRect(icon, new(box.Position + (box.Size - fits) / 2, fits), false);
        }
        else canvas.DrawRect(box, Look.SideTrack);

        // A single line stands in the middle of the picture.
        float y = top + (height - title.Length * line - text.Length * under) / 2;
        float right = Look.SettingsLeft + Look.SettingsWidth - Look.SettingsPadding;
        paint.Line(fonts.Regular, row.Value, small, right - Paint.Width(fonts.Regular, row.Value, small), y + line / 2, current ? Look.White : Look.Value);
        foreach (var part in title)
        {
            paint.Line(fonts.Strong, part, body, TextLeft, y + line / 2, row.Covered ? Look.Muted : Look.Text);
            y += line;
        }
        foreach (var part in text)
        {
            paint.Line(fonts.Regular, part, small, TextLeft, y + under / 2, Look.Dim);
            y += under;
        }
    }
}
