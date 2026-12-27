namespace Sofaro.Core;

// What is seen at one moment: a picture, the next one while it fades in, and the size of both.
public readonly record struct ShownPicture(int Picture, int? Next, float Blend, float Size, float NextSize);

/// <summary>The pictures of a game one after the other, for games without a video. Only times and sizes, so it needs no screen.
/// Still: the player wants less motion, then they only change.</summary>
public sealed class PictureShow(int count, bool still)
{
    public const double Each = 5, Fade = .7;
    private const float Small = .94f;
    private const double AtOnce = 1; // So long after its beginning "back" means the picture before.

    public int Count => count;
    public double Length => Count * Each;

    public ShownPicture At(double seconds)
    {
        int picture = Math.Clamp((int)Math.Floor(seconds / Each), 0, Count - 1);
        double inside = Math.Clamp(seconds - picture * Each, 0, Each);
        bool fades = !still && picture + 1 < Count && inside > Each - Fade;
        return new(picture, fades ? picture + 1 : null, fades ? (float)((inside - (Each - Fade)) / Fade) : 0, Size(picture, inside + (picture > 0 ? Fade : 0)), fades ? Size(picture + 1, inside - (Each - Fade)) : 1);
    }

    // Grows evenly as long as it is seen, with both fades. Every second one shrinks instead.
    private float Size(int picture, double seen)
    {
        if (still) return 1;
        float part = (float)Math.Clamp(seen / (Each + Fade), 0, 1);
        return picture % 2 == 0 ? Small + (1 - Small) * part : 1 - (1 - Small) * part;
    }

    // Where a press on left or right leads.
    public double Jump(double at, int step)
    {
        int picture = Math.Clamp((int)Math.Floor(at / Each), 0, Count - 1);
        if (step > 0) return picture + 1 < Count ? (picture + 1) * Each : at;
        return Math.Max(0, picture - (at - picture * Each < AtOnce ? 1 : 0)) * Each;
    }

    // One large picture alone would be seen for five seconds only. So it is seen whole and then from near, first its left and then its right side.
    // A picture that is too small for that stays whole.
    public static (int X, int Y, int Width, int Height)[] Shots(int width, int height)
    {
        const int least = 480; // Points of a near one, or it gets soft on a television.
        (int, int, int, int) whole = (0, 0, width, height);
        bool wide = width > height * 2.2;
        int high = (int)(Math.Min(height, width * 9 / 16) * (wide ? 1 : .62)), across = high * 16 / 9;
        if (width <= 0 || height <= 0 || across < least || across > width * .8) return width > 0 && height > 0 ? [whole] : [];
        // People and names stand a little above the middle.
        int side = (width - across) / 20, top = (int)((height - high) * .4);
        return [whole, (side, top, across, high), (width - across - side, top, across, high)];
    }

    // Old televisions had no square points, so a picture of 256 x 224 was meant to be 4:3. Handhelds and everything larger are
    // as they are. Gives the width for a height of 1.
    public static double Form(int width, int height, bool handheld)
    {
        double own = width / (double)Math.Max(1, height);
        // Three screens side by side, or something that is no picture of a game.
        if (handheld || Math.Max(width, height) > 384 || Math.Min(width, height) > 288 || own is > 2 or < .5 || Math.Min(width, height) < 100) return own;
        return width >= height ? 4 / 3d : 3 / 4d;
    }
}
