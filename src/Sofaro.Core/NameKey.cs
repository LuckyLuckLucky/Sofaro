using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sofaro.Core;

// Two names of the same game have the same key. Every word and every number counts: "Portal" is not "Portal 2" and not
// "Portal Soundtrack". Only the spelling is ignored: case, accents, punctuation, "the" and "and", "II" for 2, spaces.
public static partial class NameKey
{
    public static string Of(string title)
    {
        var plain = new StringBuilder();
        foreach (char c in Decomposed(Marks().Replace(title, "")))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(char.ToLowerInvariant(c));
        var key = new StringBuilder();
        foreach (Match match in Word().Matches(plain.ToString()))
        {
            var word = match.Value;
            if (word is "the" or "and") continue;
            if (key.Length > 0) word = Roman(word);
            // "BoxBoy" is "Box Boy", but "1 2" is not "12".
            if (key.Length > 0 && char.IsDigit(key[^1]) && char.IsDigit(word[0])) key.Append(' ');
            key.Append(word);
        }
        return key.ToString();
    }

    // Whether a Steam id from a game folder can be right: some copies carry the id of another game. Copied folders often have a
    // number behind the name ("Balatro 768"). One or two digits are a sequel: the id of "Hades" is wrong for "Hades II".
    public static bool Fits(string ours, string theirs)
    {
        string own = Of(Short(ours)), other = Of(Short(theirs));
        if (other.Length == 0 || !own.StartsWith(other, StringComparison.Ordinal)) return false;
        var rest = own[other.Length..].Trim();
        return rest.Length == 0 || rest.Length is >= 3 and <= 5 && rest.All(char.IsAsciiDigit);
    }

    // The words of a title as they are compared, "II" as 2, without what stands in brackets behind it.
    internal static string[] Words(string title)
    {
        var plain = new StringBuilder();
        foreach (char c in Decomposed(Marks().Replace(Short(title), "")))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(char.ToLowerInvariant(c));
        return [.. Word().Matches(plain.ToString()).Select((match, at) => at == 0 ? match.Value : Roman(match.Value))];
    }

    // Not I, V and X: "Mega Man X" is not the tenth.
    private static string Roman(string word) => word switch
    {
        "ii" => "2", "iii" => "3", "iv" => "4", "vi" => "6", "vii" => "7", "viii" => "8", "ix" => "9", _ => word
    };

    private static string Decomposed(string text)
    {
        try { return text.Normalize(NormalizationForm.FormKD); }
        // Windows allows file names that are not valid text.
        catch (ArgumentException) { return text; }
    }

    // Without "(USA)", "[!]" and everything after them. A name that starts with a bracket keeps it.
    public static string Short(string name) => Tags().Replace(name, "") is { Length: > 0 } title ? title : name;

    [GeneratedRegex("['’`™®©]")] private static partial Regex Marks();
    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Word();
    [GeneratedRegex(@"\s*[\(\[].*$", RegexOptions.Singleline)] private static partial Regex Tags();
}
