using Godot;

namespace Sofaro.Shell;

internal static partial class Look
{
    // The large picture of a game. A picture that is smaller than this is shown whole beside the text and not over the whole screen.
    internal const int ArtLeast = 900;
    internal const float ArtSeconds = .35f;
    internal const int ArtTitle = 76, ArtLine = 760, ArtFoot = 118;
    // The part of the screen for a picture that is shown whole: left, top, right, bottom.
    internal static readonly Rect2 ArtBeside = new(.52f, .13f, .43f, .70f);
    // So dark at the left, at the bottom and behind the clock that white text can be read over every picture.
    private const float ArtShadeLeft = .86f, ArtShadeBottom = .92f, ArtShadeWide = .66f, ArtShadeHigh = .46f, ArtShadeTop = .62f, ArtShadeClock = .17f;

    internal static (Vector2[] Points, Color[] Colours)[] ArtShade(Vector2 size)
    {
        Color none = new(0, 0, 0, 0);
        float wide = size.X * ArtShadeWide, top = size.Y * (1 - ArtShadeHigh), clock = size.Y * ArtShadeClock;
        return [([new(0, 0), new(wide, 0), new(wide, size.Y), new(0, size.Y)], [new(0, 0, 0, ArtShadeLeft), none, none, new(0, 0, 0, ArtShadeLeft)]),
            ([new(0, top), new(size.X, top), new(size.X, size.Y), new(0, size.Y)], [none, none, new(0, 0, 0, ArtShadeBottom), new(0, 0, 0, ArtShadeBottom)]),
            ([new(0, 0), new(size.X, 0), new(size.X, clock), new(0, clock)], [new(0, 0, 0, ArtShadeTop), new(0, 0, 0, ArtShadeTop), none, none])];
    }

    internal static Color Faded(float part) => new(1, 1, 1, part);
}
