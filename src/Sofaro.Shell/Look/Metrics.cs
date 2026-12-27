using Sofaro.Core;

namespace Sofaro.Shell;

internal static partial class Look
{
    internal const int ShelfCases = 10, ShelfLeft = 2, ShelfMargin = 8;
    internal const long CoverBudget = 256L * 1024 * 1024;
    internal const int ArtVariants = 12;
    internal static int ArtIndex(string id) => (int)(CoverPalette.TitleHash(id) % ArtVariants);
    internal static CoverPalette ArtPalette(int index) => CoverPalette.Placeholder($"Cover {index * 7919}");

    internal static Rgb ArtGround(CoverPalette palette)
    {
        var far = palette.Far;
        return new((byte)(far.R / 3), (byte)(far.G / 3), (byte)(far.B / 3));
    }

    internal static bool LiesFlat(float width, float height) => height < width * .45f;
    internal static bool StandsOnEdge(float width, float height, float depth) => height > width && width < depth * .5f;

    internal static float FitScale(float width, float available) => width <= available ? 1 : available / width;

    // Temporary until it was seen: one line in the free band above the cases, because beside them a title
    // of two lines lies over the left ones.
    internal const int ShelfTitleY = 178, ShelfTitleHeight = 128;

    internal static float ShelfTitleScale(float width, float height, float available, float factor) =>
        Math.Min(FitScale(width, available), FitScale(height, Math.Min(ShelfTitleHeight, ShelfTitleRoom(factor))));

    internal static int WordWidth(string title, Func<string, float> measure) =>
        (int)Math.Ceiling(title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(word => System.Globalization.StringInfo.ParseCombiningCharacters(word).Length <= 14)
            .Select(measure).DefaultIfEmpty().Max());

    internal const float Width = .96f, Height = 1.32f, Depth = .12f, Border = .034f;
    internal const float FrontWidth = Width - Border, FrontHeight = Height - Border;
    // Beside the text at the left there is no room, so a wide case grows to the right.
    internal static float CaseShift(float width) => Math.Max(0, (width - Width) / 2);
    private const int MaxCoverHeight = 1200;

    // The part of a cover that is shown. What is too wide is cut at both sides, what is too tall only below: most covers have their title at the top.
    internal static (float U, float V, float X, float Y) FrontCrop(int width, int height, float frontWidth = FrontWidth, float frontHeight = FrontHeight)
    {
        float ratio = frontWidth / frontHeight * height / width;
        float u = Math.Min(1, ratio), v = Math.Min(1, 1 / ratio);
        return (u, v, (1 - u) / 2, 0);
    }

    // A cover on the display of a console, for a game without a scene: without the strip that names the console. The Game Boys have it at the left,
    // all others at the top.
    internal static (float U, float V, float X, float Y) DisplayCrop(int width, int height, float wide, float high, bool left)
    {
        const float strip = .14f;
        var (u, v, _, _) = left ? FrontCrop(Math.Max(1, (int)(width * (1 - strip))), height, wide, high) : FrontCrop(width, Math.Max(1, (int)(height * (1 - strip))), wide, high);
        return left ? (u * (1 - strip), v, strip + (1 - u) * (1 - strip) / 2, (1 - v) / 2) : (u, v * (1 - strip), (1 - u) / 2, strip);
    }

    internal static (int Width, int Height) CoverSize(int width, int height) =>
        height <= MaxCoverHeight ? (width, height) :
            (Math.Max(1, (int)Math.Round((double)width * MaxCoverHeight / height)), MaxCoverHeight);

    internal const int BaseHeight = 900, ClockY = 74;
    internal const float Leading = .98f;
    internal const int Title = 100, Body = 26, Button = 28, Hints = 22, Clock = 24;
    internal const int ButtonHeight = 72, Radius = 18, Margin = 80, Frame = 4;
    internal const float MotionSeconds = .180f;
    // Text on the canvas follows the setting. Print on the cases is part of the object and does not.
    // All numbers are written for Large, which is 1. Normal is smaller and Very large larger.
    internal static float TextFactor { get; private set; } = new Settings().TextFactor;
    internal static void Use(Settings settings) => (TextFactor, now, DayTime.TwelveHours) = (settings.TextFactor, settings.HighContrast ? Colours.High : Colours.Approved, settings.TwelveHours);
    internal static int TextSize(int size) => TextSize(size, TextFactor);
    // 19 on this canvas are 23 pixels at 1080p, the smallest text Apple allows on a television.
    internal const int SmallestText = 19;
    internal static int TextSize(int size, float factor) => Math.Max(Math.Min(size, SmallestText), (int)Math.Round(size * factor));
    // The large titles of home and details lose more than the text below Large. They stood out most.
    internal static int TitleSize(int size) => TitleSize(size, TextFactor);
    internal static int TitleSize(int size, float factor) => (int)Math.Round(size * (factor < 1 ? 1 - 1.5f * (1 - factor) : factor));
    internal static int ButtonSize(float factor) => Grown(ButtonHeight, 0, factor);
}
