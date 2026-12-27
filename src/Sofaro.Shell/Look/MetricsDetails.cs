namespace Sofaro.Shell;

// The details screen on a canvas of 1600 x 900, as in the approved picture.
internal static partial class Look
{
    internal const int DetailsTitle = 76, DetailsBody = 25, DetailsValue = 23;
    // A logo is as high as a title of two lines, or a narrow one could not be read.
    internal const float LogoHeight = 1.9f;
    internal const int DetailsWidth = 700, DetailsIndent = -4, DetailsRow = 66, DetailsColumnGap = 40;
    internal const int RingWidth = 4, RingGap = 5;
    internal const float PressedBy = 5, PressedDark = .2f; // A button while it is held down.
    internal const int ArrowWidth = 10, ArrowHeight = 20, ArrowLeft = 2, ArrowStroke = 3, ArrowText = 28;
    internal const int DetailsHeaderEnd = 100, DetailsHintSpace = 92;
    internal const int DetailsLineGap = 16;
    private const int DetailsTop = 182, DetailsButtonGap = 32, DetailsRowsGap = 62, DetailsTextGap = 32, DetailsAfterText = 24, DetailsAboutGap = 4;
    internal const int DetailsMostLines = 4, TextFrame = 20, TextFrameTop = 14;
    internal const int ReaderTop = 128, ReaderBar = 800, ReaderBarWidth = 4;
    private const float DetailsLeading = 1.4f;

    internal static int DetailsRowSize(float factor) => Grown(DetailsRow, 0, factor);
    internal static float DetailsLine(float factor) => TextSize(DetailsBody, factor) * DetailsLeading;

    internal static float DetailsAbout(float factor) => TextSize(DetailsValue, factor) * DetailsLeading;

    // Tops of the parts. Lines: how many of the wanted ones there is room for. Short: the row about the last session has to go,
    // because the line under the title says when that was. NoLength: so has the last row about the play length. Alone: so have all.
    internal readonly record struct DetailsParts(float Title, float About, float Line, float Button, float Text, float Rows, int Lines, bool Short, bool NoLength = false, bool Alone = false);

    // Large text and long titles move everything up instead of into the hints. Then the text gets fewer lines, but never none.
    // Reason: the text says why the game cannot start. Nothing is more important, so the rows go before one of its lines does.
    internal static DetailsParts PlaceDetails(float title, bool about, int rows, bool session, int lines, float canvas, float factor, bool length = false, bool reason = false)
    {
        float limit = canvas - DetailsHintSpace, line = DetailsLine(factor), row = DetailsRowSize(factor);
        float under = title + DetailsLineGap, play = under + (about ? DetailsAbout(factor) + DetailsAboutGap : 0);
        float button = play + line + DetailsButtonGap, text = button + ButtonSize(factor) + DetailsTextGap;
        bool less = false, none = false, alone = false;
        if (reason)
        {
            less = session && TooHigh();
            none = length && TooHigh();
            alone = TooHigh();
        }
        while (lines > 1 && TooHigh()) lines--;
        if (session && TooHigh()) less = true;
        if (length && TooHigh()) none = true;
        float top = Math.Min(DetailsTop + (canvas - BaseHeight) / 2, limit - Height());
        return new(top, top + under, top + play, top + button, top + text, top + First(), lines, less, none, alone);

        bool TooHigh() => Height() > limit - DetailsHeaderEnd;

        float First() => lines > 0 ? text + lines * line + DetailsAfterText : button + ButtonSize(factor) + DetailsRowsGap;
        float Height()
        {
            int shown = alone ? 0 : rows - (less ? 1 : 0) - (none ? 1 : 0);
            return shown > 0 ? First() + shown * row : lines > 0 ? text + lines * line : button + ButtonSize(factor);
        }
    }

    // The stage of a trailer. Nothing lies on the video, so the title above it and the hints below it keep their room.
    internal const int TrailerTop = 104, TrailerSpace = 106, TrailerUnderTitle = 14, TrailerProgress = 98, TrailerProgressHeight = 4, PictureGap = 6, TrailerLargest = 3;

    internal static (float X, float Y, float Width, float Height) TrailerFrame(float width, float height, float factor)
    {
        float top = Math.Max(TrailerTop, MathF.Ceiling(ClockY + TextSize(DetailsBody, factor) * .6f) + TrailerUnderTitle);
        float high = height - TrailerSpace - top, wide = Math.Min(MathF.Round(high * 16 / 9), width - 2 * Margin);
        return ((width - wide) / 2, top, wide, high);
    }

    // Always whole and never stretched. A very small video gets three times its size, not more.
    internal static (float X, float Y, float Width, float Height) PlaceTrailer(int videoWidth, int videoHeight, float width, float height, float factor)
    {
        var frame = TrailerFrame(width, height, factor);
        float scale = Math.Min(TrailerLargest, Math.Min(frame.Width / videoWidth, frame.Height / videoHeight));
        float w = videoWidth * scale, h = videoHeight * scale;
        return (frame.X + (frame.Width - w) / 2, frame.Y + (frame.Height - h) / 2, w, h);
    }
}
