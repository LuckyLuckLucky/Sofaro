namespace Sofaro.Shell;

// The list of achievements on a canvas of 1600 x 900. It keeps the title, the rows and the left side of the settings.
internal static partial class Look
{
    internal const int AchievementPicture = 60, AchievementEdge = 12, AchievementGap = 20;
    internal const int NotesWidth = SettingsLeft - Margin - 40, NotesTop = 34;

    // Title, rows and the end of the rows from the top.
    internal static (float Title, float Rows, float End) PlaceAchievements(float canvas, float factor)
    {
        float middle = (canvas - BaseHeight) / 2;
        return (Grown(190, -80, factor) + middle, Grown(292, -88, factor) + middle, canvas - DetailsHintSpace);
    }

    internal static float AchievementLine(float factor) => TextSize(DetailsValue, factor) * 1.35f;

    // Nothing in a row is cut: it grows with its text. The picture stands beside it.
    internal static float AchievementRow(int titles, int lines, float factor) =>
        Math.Max(Grown(AchievementPicture, 24, factor), titles * SettingsLine(factor) + lines * AchievementLine(factor)) + 2 * AchievementEdge;

    // The first row on the screen, so that the selected one is there as a whole. Moves as little as possible. Only the rows that are
    // looked at get measured, the list can have hundreds.
    internal static int FirstAchievement(int first, int selected, int rows, float room, Func<int, float> height)
    {
        if (rows == 0) return 0;
        first = Math.Clamp(first, 0, selected);
        float used = height(selected);
        int least = selected;
        while (least > first && used + SettingsRowGap + height(least - 1) <= room) used += SettingsRowGap + height(--least);
        if (least > first) return least;
        // After a change of the size or the list: no empty space below the last row.
        for (int i = selected + 1; i < rows && used <= room; i++) used += SettingsRowGap + height(i);
        while (first > 0 && used + SettingsRowGap + height(first - 1) <= room) used += SettingsRowGap + height(--first);
        return first;
    }
}
