namespace Sofaro.Shell;

// The keyboard on a canvas of 1600 x 900, after the pictures in design/062. First version: its look is not approved yet.
internal static partial class Look
{
    internal const int KeysSide = 100, KeyRadius = 14, KeySpace = 8, FieldHeight = 78, FieldPadding = 26, FieldText = 32, CursorWidth = 3, KeyText = 30;
    internal const int VariantRise = 10, MostResults = 8;

    // Title, field, first row of keys, size of a key, first result, height of a result, and how many fit.
    internal static (float Title, float Field, float FieldHeight, float Keys, float Key, float Width, float Results, float Result, int Most) PlaceKeys(
        int rows, int columns, float canvas, float factor)
    {
        float middle = (canvas - BaseHeight) / 2, limit = canvas - DetailsHintSpace - KeySpace;
        float title = Grown(136, -40, factor) + middle, field = Grown(226, -60, factor) + middle, high = Grown(FieldHeight, 24, factor);
        float keys = field + high + 30, key = Math.Min(columns > 7 ? Grown(64, 0, factor) : Grown(70, 24, factor), (limit - keys + KeySpace) / rows - KeySpace);
        float result = Grown(62, 40, factor);
        return (title, field, high, keys, key, columns * (key + KeySpace) - KeySpace, keys, result, Math.Clamp((int)((limit - keys) / result), 1, MostResults));
    }
}
