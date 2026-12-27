using System.Globalization;
using System.Text.RegularExpressions;

namespace Sofaro.Integrations.Local;

// Names from folder names. The words are compared to choose the program, the title is what the player reads.
internal static partial class GameTitle
{
    // "SuperOdysseyRecomp" and "super-odyssey-pc-recomp" have the same words.
    internal static HashSet<string> Words(string name) =>
        [.. Word().Matches(name).Select(word => word.Value.ToLowerInvariant()).Where(word => word.Length > 1 && !Noise().IsMatch(word))];

    internal static string Plain(string name) => string.Concat(name.ToLowerInvariant().Where(char.IsLetterOrDigit));

    // "Hades II" for "Hades II-691", null without such an ending. Four digits that can be a year stay.
    internal static string? WithoutNumber(string folder) => Numbered().Match(folder) is { Success: true } match && int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture) is not (>= 1980 and <= 2039) ? match.Groups[1].Value : null;

    // "Moon" and "SomeSite" for "Moon-SomeSite", null without such an ending. By itself that proves nothing: "Spider-Man".
    internal static (string Name, string Ending)? WithoutEnding(string folder) => Ended().Match(folder) is { Success: true } match ? (match.Groups[1].Value, match.Groups[2].Value) : null;

    // An ending that at least three folders share says where they come from, not what they are called.
    internal static string[] SharedEndings(IEnumerable<string> folders) =>
        [.. folders.Select(Parts).Where(parts => parts.Length > 1).GroupBy(parts => parts[^1], StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() >= 3 && !group.Key.All(char.IsDigit)).Select(group => group.Key)];

    internal static string Clean(string folder, string[] sharedEndings)
    {
        var parts = Parts(Brackets().Replace(folder, " ")).ToList();
        if (parts.Count > 1 && sharedEndings.Contains(parts[^1], StringComparer.OrdinalIgnoreCase)) parts.RemoveAt(parts.Count - 1);
        // The first word always stays: "2.0" or "GOG" alone can be a name.
        for (int i = parts.Count - 1; i > 0; i--)
            if (Noise().IsMatch(parts[i])) parts.RemoveAt(i);
        var title = parts.Count == 1 && Sentence().IsMatch(parts[0]) ? Apart(parts[0]) : string.Join(' ', parts);
        if (title.Length == 0) return folder;
        return title == title.ToLowerInvariant() ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(title) : title;
    }

    // "Climb the Tower" for "ClimbTheTower". No store finds it written as one word.
    private static string Apart(string name) =>
        string.Join(' ', SentenceWord().Matches(name).Select((word, at) => at > 0 && Small().IsMatch(word.Value) ? word.Value.ToLowerInvariant() : word.Value));

    // With spaces in the name, hyphens and dots belong to it: "Half-Life 2", "S.T.A.L.K.E.R. Trilogy", "Dr. Mario".
    // Without spaces they stand for them, except a single hyphen between two capital words: "Spider-Man".
    private static string[] Parts(string folder)
    {
        folder = folder.Trim();
        if (folder.Contains(' ') || Hyphenated().IsMatch(folder)) return folder.Split([' ', '_'], StringSplitOptions.RemoveEmptyEntries);
        var whole = Version().Replace(folder, " ");
        return whole.Split([' ', '_', '-', '.'], StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } parts ? parts : [folder];
    }

    [GeneratedRegex(@"\p{Lu}+(?!\p{Ll})|\p{Lu}?\p{Ll}+|\p{Lo}+|\d+")] private static partial Regex Word();
    [GeneratedRegex(@"^(v\d+|v?\d+(\.\d+)+\w?|build\.?\d*|x64|x86|win(32|64)?|windows|pc|portable|repack|gog|demo\d+)$", RegexOptions.IgnoreCase)] private static partial Regex Noise();
    [GeneratedRegex(@"(?<=[-_. ])v?\d+(\.\d+)+\w?(?=$|[-_ ])", RegexOptions.IgnoreCase)] private static partial Regex Version();
    [GeneratedRegex(@"^\p{Lu}\p{Ll}+-\p{Lu}\p{Ll}+$")] private static partial Regex Hyphenated();
    [GeneratedRegex(@"^(.*\S)\s*-([0-9]{1,6})$")] private static partial Regex Numbered();
    [GeneratedRegex(@"^(.*\S)\s*-([\p{L}\p{N}.]*\p{L}[\p{L}\p{N}.]*)$")] private static partial Regex Ended();
    // At least three words. Two are often one name, like "BioShock".
    [GeneratedRegex(@"^(\p{Lu}\p{Ll}+){3,}\d*$")] private static partial Regex Sentence();
    [GeneratedRegex(@"\p{Lu}\p{Ll}+|\d+")] private static partial Regex SentenceWord();
    [GeneratedRegex("^(The|Of|And|In|On|To|An|At|For|With|From|Or)$")] private static partial Regex Small();
    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]")] private static partial Regex Brackets();
}
