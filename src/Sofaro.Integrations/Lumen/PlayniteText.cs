using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Sofaro.Integrations.Lumen;

// Playnite keeps descriptions as HTML of any origin. Sofaro shows plain text with line breaks.
internal static partial class PlayniteText
{
    private const int Longest = 6000;

    // The last line can name the source. It is kept apart, so that it stays when the text is shortened.
    internal static (string? Text, string? Credit) Plain(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return (null, null);
        if (html.Length > 20 * Longest) html = html[..(20 * Longest)];
        html = WebUtility.HtmlDecode(Tag().Replace(Break().Replace(Hidden().Replace(html, " "), "\n"), ""));
        List<string> lines = [.. html.Split('\n').Select(line => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Where(line => line.Length > 0)];
        string? credit = null;
        if (lines.Count > 1 && lines[^1].StartsWith("Source: ", StringComparison.Ordinal) && lines[^1].Length < 300)
        {
            credit = lines[^1]["Source: ".Length..];
            lines.RemoveAt(lines.Count - 1);
        }
        var text = string.Join('\n', lines);
        if (text.Length > Longest) text = text[..(char.IsHighSurrogate(text[Longest - 1]) ? Longest - 1 : Longest)].TrimEnd() + "…";
        return (text.Length == 0 ? null : text, credit);
    }

    // Lumen wrote some German texts itself, everything else is English.
    internal static string Language(string? text) => text != null && German().Count(text) > English().Count(text) ? "german" : "english";

    // "1994-3-5" becomes "1994-03-05", and an impossible day leaves the month.
    internal static string? Released(string? date)
    {
        if (date == null || Date().Match(date) is not { Success: true } parts) return null;
        int year = Number(1);
        if (year is < 1950 or > 2100) return null;
        int month = Number(2), day = Number(3);
        if (month is < 1 or > 12) return year.ToString(CultureInfo.InvariantCulture);
        return day < 1 || day > DateTime.DaysInMonth(year, month) ? $"{year}-{month:00}" : $"{year}-{month:00}-{day:00}";

        int Number(int part) => parts.Groups[part] is { Success: true } found ? int.Parse(found.Value, CultureInfo.InvariantCulture) : 0;
    }

    [GeneratedRegex(@"<!--.*?(-->|$)|<(script|style)\b[^>]*>.*?(</\2\s*>|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)] private static partial Regex Hidden();
    [GeneratedRegex(@"<br\b[^<>]*>|</?(p|div|li|ul|ol|h[1-6])\b[^<>]*>|\r\n?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Break();
    [GeneratedRegex(@"</?[a-z][^<>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Tag();
    [GeneratedRegex(@"\b(der|die|das|und|ist|ein|eine|mit|von)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex German();
    [GeneratedRegex(@"\b(the|and|of|is|a|an|in|to|with)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex English();
    [GeneratedRegex(@"^([0-9]{4})(?:-([0-9]{1,2})(?:-([0-9]{1,2}))?)?$", RegexOptions.CultureInvariant)] private static partial Regex Date();
}
