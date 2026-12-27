using System.Text.RegularExpressions;

namespace Sofaro.Integrations.Local;

/// <summary>Finds the manuals (.pdf) that lie with a game: beside the file of an emulated game or in a folder "manuals" there, and in the folder of a PC game.
/// After Lumen 1.5 (Manuals.cs). The best one comes first: a real manual, then the language of the player, then English.</summary>
public static partial class ManualFiles
{
    private const int Deepest = 3, Most = 30;
    private const long Largest = 1L << 30;
    private static readonly EnumerationOptions Quiet = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };

    // Rom: the file of an emulated game, or its folder. Language: two letters, "de".
    public static string[] OfRom(string rom, string language)
    {
        if (Path.GetDirectoryName(rom) is not { } folder) return [];
        var name = Directory.Exists(rom) ? Path.GetFileName(rom) : Path.GetFileNameWithoutExtension(rom);
        // "Mario 2.pdf" belongs to another game than "Mario", so only words about a manual or a language may follow.
        bool Fits(string file) => Path.GetFileNameWithoutExtension(file) is var other && other.StartsWith(name, StringComparison.OrdinalIgnoreCase) && Rest().IsMatch(other[name.Length..]);
        return Sorted(new[] { folder, Path.Combine(folder, "manuals"), Path.Combine(folder, "manual") }.Where(Directory.Exists).SelectMany(place => Files(place, 0)).Where(Fits)
            .Concat(Directory.Exists(rom) ? Files(rom, 1).Where(IsOne) : []), language);
    }

    public static string[] OfFolder(string folder, string language) =>
        folder.Length <= 3 || !Directory.Exists(folder) ? [] : Sorted(Files(folder, Deepest).Where(IsOne), language);

    private static bool IsOne(string file) => !Other().IsMatch(Path.GetFileName(file));

    private static IEnumerable<string> Files(string folder, int deeper)
    {
        string[] files = [], inner = [];
        try
        {
            files = Directory.GetFiles(folder, "*.pdf", Quiet);
            if (deeper > 0) inner = Directory.GetDirectories(folder, "*", Quiet);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return files.Concat(inner.SelectMany(one => Files(one, deeper - 1)));
    }

    private static string[] Sorted(IEnumerable<string> files, string language) => [.. files.Distinct(StringComparer.OrdinalIgnoreCase).Where(file => Length(file) is > 0 and < Largest)
        .OrderByDescending(file => Named().IsMatch(Path.GetFileName(file))).ThenBy(file => Language(file) is var its && its == language ? 0 : its == "en" ? 1 : its == null ? 2 : 3)
        .ThenBy(file => file, StringComparer.OrdinalIgnoreCase).Take(Most)];

    private static long Length(string file)
    {
        try { return new FileInfo(file).Length; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 0; }
    }

    // From the name of the file: "DE_Book.pdf", "manual (Germany).pdf", "guide-en.pdf".
    internal static string? Language(string file)
    {
        foreach (Match word in Words().Matches(Path.GetFileNameWithoutExtension(file)))
            if (word.Value.ToLowerInvariant() switch
            {
                "de" or "ger" or "deu" or "german" or "deutsch" or "germany" => "de", "en" or "eng" or "english" or "usa" or "uk" or "europe" => "en",
                "fr" or "fra" or "french" or "francais" or "france" => "fr", "es" or "spa" or "spanish" or "espanol" or "spain" => "es", "it" or "ita" or "italian" or "italiano" or "italy" => "it",
                "nl" or "dutch" => "nl", "pl" or "polish" => "pl", "ru" or "russian" => "ru", "pt" or "portuguese" => "pt", "ja" or "jp" or "jpn" or "japanese" or "japan" => "ja",
                "ko" or "korean" => "ko", "zh" or "cn" or "chinese" or "china" => "zh", _ => null
            } is { } language) return language;
        return null;
    }

    private const string Manual = "manual|anleitung|handbuch|spielanleitung|instruction|instructions|booklet|guide";

    [GeneratedRegex(@"[\p{L}]+")] private static partial Regex Words();
    [GeneratedRegex(Manual, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Named();
    [GeneratedRegex(@"^([\s._\-()\[\]]*(" + Manual + @"|de|en|fr|es|it|ger|eng|german|english|deutsch|germany|usa|europe|world))*[\s._\-()\[\]]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Rest();
    // Lies in many folders and is nothing to read on a sofa.
    [GeneratedRegex(@"eula|licen[sc]e|lizenz|read.?me|credits|changelog|third.?party|notices?\b|privacy|terms|copyright", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Other();
}
