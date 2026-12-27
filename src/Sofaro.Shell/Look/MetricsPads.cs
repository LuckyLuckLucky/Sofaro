namespace Sofaro.Shell;

// The page that tests the controllers, on a canvas of 1600 x 900. First version: its look is not approved yet.
internal static partial class Look
{
    internal const int PadsTitleTop = 118, PadsTop = 206, PadsBottom = 120, PadsGap = 28, PadsMost = 4;
    // One controller is drawn on a card of this size and then made larger or smaller.
    internal const int PadCardWidth = 700, PadCardHeight = 420, PadStick = 54, PadKnob = 20, PadFace = 21, PadSpread = 40, PadBar = 14, PadBarWidth = 130, PadSmall = 19;

    // Place and scale of each card. One is drawn large, two side by side, more in two rows.
    internal static (float X, float Y, float Scale)[] PlacePads(int count, float width, float height)
    {
        count = Math.Min(count, PadsMost);
        if (count == 0) return [];
        int columns = count == 1 ? 1 : 2, rows = (count + 1) / 2;
        float room = width - 2 * Margin, high = height - PadsTop - PadsBottom;
        float scale = Math.Min(1.25f, Math.Min((room - (columns - 1) * PadsGap) / columns / PadCardWidth, (high - (rows - 1) * PadsGap) / rows / PadCardHeight));
        float wide = PadCardWidth * scale, tall = PadCardHeight * scale;
        float left = Margin + (room - columns * wide - (columns - 1) * PadsGap) / 2;
        return [.. Enumerable.Range(0, count).Select(i => (left + i % columns * (wide + PadsGap), PadsTop + i / columns * (tall + PadsGap), scale))];
    }
}
