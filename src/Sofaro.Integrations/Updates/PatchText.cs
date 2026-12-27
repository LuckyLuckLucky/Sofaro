using System.Net;
using System.Text.RegularExpressions;

namespace Sofaro.Integrations.Updates;

/// <summary>The notes of an update as plain text. GitHub writes Markdown, Steam its own marks in brackets, and both let HTML through.</summary>
public static partial class PatchText
{
    public static string Plain(string text, int most)
    {
        text = text.ReplaceLineEndings("\n");
        text = Pictures().Replace(text, "");
        text = Items().Replace(text, "\n• ");
        text = Links().Replace(text, "$1");
        text = Marks().Replace(text, "\n");
        text = WebUtility.HtmlDecode(Tags().Replace(text, ""));
        text = Heads().Replace(text, "");
        text = Points().Replace(text, "• ");
        text = text.Replace("**", "").Replace("__", "").Replace("`", "");
        text = string.Concat(text.Where(sign => sign == '\n' || !char.IsControl(sign)));
        text = Empty().Replace(string.Join('\n', text.Split('\n').Select(line => line.Trim())), "\n\n").Trim();
        if (text.Length <= most) return text;
        // Never in the middle of a character of two halves, and best at the end of a line.
        int end = text.LastIndexOf('\n', most - 1, Math.Min(400, most));
        if (end <= 0) end = char.IsHighSurrogate(text[most - 2]) ? most - 2 : most - 1;
        return text[..end].TrimEnd() + "\n…";
    }

    [GeneratedRegex(@"\[img[^\]]*\].*?\[/img\]|\{STEAM_CLAN_IMAGE\}\S*|!\[[^\]]*\]\([^)]*\)|<!--.*?-->|\[previewyoutube[^\]]*\](\[/previewyoutube\])?", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex Pictures();
    [GeneratedRegex(@"\n?\s*\[\*\]\s*(\[p[^\]]*\]\s*)?|<li[^>]*>\s*(<p>\s*)?", RegexOptions.IgnoreCase)] private static partial Regex Items();
    [GeneratedRegex(@"\[([^\]\n]+)\]\((?:[^()\s]|\([^()\s]*\))*\)")] private static partial Regex Links();
    [GeneratedRegex(@"\[/?(h\d|list|olist|p|quote|code|table|tr|hr)[^\]]*\]|</?(p|br|div|ul|ol|h\d|details|summary|tr)\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Marks();
    [GeneratedRegex(@"\[/?(b|i|u|url|th|td|strike|spoiler|noparse|/\*)(=[^\]]*)?\]|<[a-z/][^>\n]*>", RegexOptions.IgnoreCase)] private static partial Regex Tags();
    [GeneratedRegex(@"^[ \t]*(#{1,6}[ \t]+|[-*_]{3,}[ \t]*$)", RegexOptions.Multiline)] private static partial Regex Heads();
    [GeneratedRegex(@"^[ \t]*[-*+][ \t]+", RegexOptions.Multiline)] private static partial Regex Points();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex Empty();
}
