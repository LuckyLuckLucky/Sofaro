using System.Globalization;

namespace Sofaro.Shell;

internal static partial class Look
{
    private const float LeastWord = .6f;

    // One line, or two with a balanced break. One word stays whole as long as it can still be read well. A longer one, or CJK, can break at a
    // grapheme boundary.
    // The scale shrinks the drawing, because a raster size per title would fill the glyph atlases.
    internal static (string[] Lines, float Scale) FitTitle(string text, float available, Func<string, float> measure)
    {
        if (measure(text) <= available) return ([text], 1);
        if (!text.Any(char.IsWhiteSpace) && FitScale(measure(text), available) is >= LeastWord and var whole) return ([text], whole);
        var breaks = StringInfo.ParseCombiningCharacters(text).Skip(1).OrderBy(i => Math.Abs(i - text.Length / 2)).ToArray();
        int split = breaks.FirstOrDefault(i => char.IsWhiteSpace(text[i]));
        if (split == 0 || Math.Min(split, text.Length - split) < text.Length / 4) split = breaks.FirstOrDefault();
        string[] lines = split == 0 ? [text] : [text[..split].TrimEnd(), text[split..].TrimStart()];
        return (lines, FitScale(lines.Max(measure), available));
    }

    // One line after the other, so that a preview of a long text measures only what it shows. A word that is wider than the
    // line breaks between two characters, as do languages without spaces.
    internal static IEnumerable<string> Lines(string text, float available, Func<string, float> measure)
    {
        var line = "";
        foreach (var piece in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var word = piece;
            var longer = line == "" ? word : line + " " + word;
            if (measure(longer) <= available)
            {
                line = longer;
                continue;
            }
            if (line != "") yield return line;
            while (measure(word) > available)
            {
                var ends = StringInfo.ParseCombiningCharacters(word);
                if (ends.Length < 2) break;
                int low = 1, high = ends.Length - 1;
                while (low < high)
                {
                    int middle = (low + high + 1) / 2;
                    if (measure(word[..ends[middle]]) <= available) low = middle;
                    else high = middle - 1;
                }
                yield return word[..ends[low]];
                word = word[ends[low]..];
            }
            line = word;
        }
        if (line != "") yield return line;
    }

    // For a value. The end of a path says more than its beginning.
    internal static string ShortenValue(string text, float available, Func<string, float> measure)
    {
        if (measure(text) <= available || !text.Contains('\\') && text.Count(one => one == '/') < 2) return Shorten(text, available, measure);
        for (int i = 1; i < text.Length - 1; i++)
            if (text[i] is '\\' or '/' && measure("…" + text[i..]) <= available) return "…" + text[i..];
        return Shorten(text[(text.LastIndexOfAny(['\\', '/'], text.Length - 2) + 1)..], available, measure);
    }

    internal static string Shorten(string text, float available, Func<string, float> measure)
    {
        if (measure(text) <= available) return text;
        var ends = StringInfo.ParseCombiningCharacters(text);
        int low = 0, high = ends.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (measure(Cut(ends[middle])) <= available) low = middle;
            else high = middle - 1;
        }
        return Cut(low == 0 ? 0 : ends[low]);

        string Cut(int end) => text[..end].TrimEnd() + "…";
    }
}
