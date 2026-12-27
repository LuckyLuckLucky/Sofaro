namespace Sofaro.Shell;

// Settings and home menu on a canvas of 1600 x 900, as in the approved pictures at Large and Very large.
internal static partial class Look
{
    internal const int OwnDot = 4;
    internal const int SettingsTitle = 52, SettingsLeft = 500, SettingsWidth = 1020, SettingsPadding = 28, SettingsRowGap = 6;
    // Beside something that stands in the room the rows are narrower. Larger text needs the whole width.
    internal const int AsideLeft = 330, AsideWidth = 600;
    internal static bool ObjectFits(float factor) => factor <= 1;
    internal static int RowsLeft(bool beside) => beside ? AsideLeft : SettingsLeft;
    internal static int RowsWidth(bool beside) => beside ? AsideWidth : SettingsWidth;
    internal const int SettingsHelpWidth = 400, SettingsHelpGap = 60, PreviewHeight = 88, PreviewGap = 34;
    internal const int SideItem = 78, SideText = 24, SideLine = 4, SideWidth = 330;
    internal const int ChevronWidth = 7, ChevronHeight = 14, ChevronGap = 18, ChevronStroke = 3;
    internal const int MenuTitle = 64, MenuTop = 270, MenuWidth = 548, MenuItem = 104, MenuGap = 10, MenuTitleGap = 44;
    internal const int MenuName = 29, MenuNote = 21, MenuIcon = 30, MenuIconGap = 24;
    internal const float SettingsDivider = 24, SettingsHelpTop = 30, SettingsAloneTop = 20;

    // Titles, rows and list grow less than the text, so that Very large still fits.
    // Below Large they shrink by three quarters of what the text does, or small text would stand in empty rows.
    internal static int Grown(int size, int more, float factor) =>
        (int)Math.Round(factor < 1 ? size * (1 - .75f * (1 - factor)) : size + more * (factor - 1));
    internal static float SettingsLine(float factor) => TextSize(DetailsBody, factor) * 1.45f;

    // Rows first, then the help. Without room for the preview the help takes the full width.
    // If even that is too much, fewer rows are visible and they scroll.
    internal static (float Title, float Rows, float Row, int Visible, bool Preview, float Help) PlaceSettings(
        int rows, float beside, float alone, float canvas, float factor)
    {
        float middle = (canvas - BaseHeight) / 2, limit = canvas - DetailsHintSpace;
        float title = Grown(190, -80, factor) + middle, top = Grown(292, -88, factor) + middle;
        float row = Grown(78, 36, factor), step = row + SettingsRowGap;
        float help = top + rows * step + SettingsDivider + SettingsHelpTop;
        if (help + beside <= limit) return (title, top, row, rows, true, help);
        int visible = rows;
        while (visible > 1 && top + visible * step + SettingsAloneTop + alone > limit) visible--;
        return (title, top, row, visible, false, top + visible * step + SettingsAloneTop);
    }

    internal static int FirstRow(int selected, int rows, int visible) => Math.Clamp(selected - visible + 1, 0, rows - visible);

    internal static string[] Wrap(string text, float available, Func<string, float> measure)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' '))
        {
            var longer = line == "" ? word : line + " " + word;
            if (line != "" && measure(longer) > available)
            {
                lines.Add(line);
                longer = word;
            }
            line = longer;
            // A path has no spaces. It goes on in the next line behind one of its folders, and without a fitting one anywhere. A long word stays whole.
            while (word.AsSpan().ContainsAny('\\', '/') && line.Length > 1 && measure(line) > available)
            {
                int end = Fitting(line, available, measure);
                int folder = line.LastIndexOfAny(['\\', '/'], end - 1);
                if (folder > 0) end = folder + 1;
                lines.Add(line[..end]);
                line = line[end..];
            }
        }
        lines.Add(line);
        return [.. lines];
    }

    // How much of the text fits into one line, at least one whole character.
    private static int Fitting(string text, float available, Func<string, float> measure)
    {
        var starts = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        if (starts.Length < 2) return text.Length;
        int low = 1, high = starts.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (measure(text[..starts[middle]]) <= available) low = middle;
            else high = middle - 1;
        }
        return starts[low];
    }
}
