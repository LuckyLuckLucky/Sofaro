namespace Sofaro.Shell;

// The first pages on a canvas of 1600 x 900: everything on the left, the object keeps the right.
internal static partial class Look
{
    internal const int WelcomeWidth = 690, WelcomePadding = 28, WelcomeGap = 10;
    // One stroke for each step of the setup.
    internal const int WelcomeStep = 36, WelcomeStepGap = 9, WelcomeStepWidth = 4;
    private const int WelcomeRow = 64, WelcomeUnderTitle = 34, WelcomeOverHelp = 26, WelcomeTop = 130;

    // So many rows are always seen: both answers to a question have to be there, or it is none.
    internal const int WelcomeLeast = 3;

    // The size of the sentence. A long one gets smaller before it takes the rows away, but never smaller than Large, or than the player has chosen.
    // Lines: how many it needs at a size.
    internal static float WelcomeHelp(int rows, Func<float, int> lines, int title, float canvas, float factor)
    {
        float help = factor;
        while (help > 1 && PlaceWelcome(rows, lines(help), title, canvas, factor, help) is var place && (place.Visible < Math.Min(rows, WelcomeLeast) || place.Over)) help = Math.Max(1, help - .05f);
        return help;
    }

    // In the middle of what is free. With very large text fewer rows are visible, and they scroll. The sentence is always whole.
    // Over: it runs into the hints.
    internal static (float Title, float Rows, float Row, float Help, int Visible, bool Over) PlaceWelcome(int rows, int lines, int title, float canvas, float factor, float? text = null)
    {
        float top = WelcomeTop, end = canvas - DetailsHintSpace, line = SettingsLine(text ?? factor);
        float row = Grown(WelcomeRow, 34, factor), help = WelcomeOverHelp + lines * line;
        float free = end - top - title - WelcomeUnderTitle - help;
        int visible = Math.Clamp((int)((free + WelcomeGap) / (row + WelcomeGap)), 1, rows);
        float height = title + WelcomeUnderTitle + visible * (row + WelcomeGap) - WelcomeGap + help;
        float begin = top + Math.Max(0, (end - top - height) / 2), first = begin + title + WelcomeUnderTitle;
        return (begin, first, row, first + visible * (row + WelcomeGap) - WelcomeGap + WelcomeOverHelp, visible, top + height > end + .01f);
    }
}
