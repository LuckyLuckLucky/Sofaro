namespace Sofaro.Shell;

// The quick menu on a canvas of 1600 x 900. It keeps the rows of the home menu, only lower, because there are more of them.
internal static partial class Look
{
    internal const float QuickTitleSmallest = .6f;
    private const int QuickTop = 130, QuickTextTop = 12, QuickRowsTop = 28, QuickNoted = 80, QuickPlain = 56;

    // In very large text a name and its value would cut each other. Beside the rows there is room.
    internal static float QuickWidth(float factor) => MenuWidth + Math.Max(0, factor - 1) * 310;

    // The notes go first when the text grows. Only then fewer rows are visible, and they scroll.
    internal static (float Title, float Text, float Rows, float Row, bool Notes, int Visible) PlaceQuick(
        int rows, int lines, float canvas, float factor)
    {
        float title = Grown(QuickTop, -60, factor) + (canvas - BaseHeight) / 2;
        float text = title + Grown(MenuTitle, 16, factor) + QuickTextTop;
        float top = text + lines * SettingsLine(factor) + QuickRowsTop;
        float room = canvas - DetailsHintSpace - top + MenuGap;
        float noted = Grown(QuickNoted, 40, factor), plain = Grown(QuickPlain, 48, factor);
        bool notes = rows * (noted + MenuGap) <= room;
        float row = Math.Min(room / rows - MenuGap, Grown(MenuItem, 52, factor));
        if (!notes) row = Math.Clamp(row, plain, noted);
        return (title, text, top, row, notes, Math.Clamp((int)(room / (row + MenuGap)), 1, rows));
    }
}
