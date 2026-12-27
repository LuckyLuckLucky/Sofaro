namespace Sofaro.Core;

// Whether the logo of a game can stand on dark ground in place of its title, and which part of the picture it is. The rules of Lumen 1.5.
public static class LogoShape
{
    // Below it the letters cannot be read on the dark ground.
    private const double LeastLight = .28;
    private const byte LeastSeen = 24; // Of the opacity. A shadow that nobody sees is margin.

    // Four bytes for each point: red, green, blue, opacity. Null: better show the title.
    public static (int X, int Y, int Width, int Height)? Of(ReadOnlySpan<byte> points, int width, int height)
    {
        if (width <= 0 || height <= 0 || points.Length < (long)width * height * 4) return null;
        int left = width, right = -1, top = height, bottom = -1;
        double light = 0, weight = 0;
        for (int y = 0; y < height; y++)
        {
            var line = points.Slice(y * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                var point = line.Slice(x * 4, 4);
                if (point[3] < LeastSeen) continue;
                (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), y);
                double seen = point[3] / 255.0;
                light += seen * (.2126 * point[0] + .7152 * point[1] + .0722 * point[2]) / 255;
                weight += seen;
            }
        }
        if (right < left || light / weight < LeastLight) return null;
        // A picture without any opening is a photograph or a box, and no logo.
        if (weight > .97 * width * height) return null;
        return (left, top, right - left + 1, bottom - top + 1);
    }

    // As large as the place allows, but a small one is not blown up to more than twice its size.
    public static (float Width, float Height) Fit(int width, int height, float wide, float high)
    {
        float scale = Math.Min(2, Math.Min(wide / width, high / height));
        return (width * scale, height * scale);
    }
}
