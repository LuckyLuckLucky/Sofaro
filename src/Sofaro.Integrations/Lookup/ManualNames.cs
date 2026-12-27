using System.Text.RegularExpressions;
using Sofaro.Core;
using Sofaro.Integrations.Local;

namespace Sofaro.Integrations.Lookup;

/// <summary>Whether a scanned manual belongs to a game. People name them as they like: "Sega Saturn Manual: D (1995)(Acclaim)(EU)", "Metroid Prime - Nintendo
/// GameCube - Mode d'emploi - France - IM-DOL-GM8P-FRA". So everything that is no title is taken away on both sides, and what is left has to be the same.</summary>
internal static partial class ManualNames
{
    // Longer names first: "Game Boy Advance" is no "Game Boy". Only what can stand in a title for nothing else.
    private static readonly (string Console, Regex Named)[] Consoles = [.. new (string, string)[]
    {
        ("Nintendo Game Boy Advance", "game ?boy ?advance|gba|agb"), ("Nintendo Game Boy Color", "game ?boy ?colou?r|gbc|cgb"), ("Nintendo Game Boy", "game ?boy|dmg"),
        ("Super Nintendo Entertainment System", "super nintendo entertainment system|super nintendo|super nes|super famicom|snes|sfc"), ("Nintendo 64", "nintendo ?64|n64"),
        ("Nintendo GameCube", "game ?cube|gcn|ngc|dol"), ("Nintendo Wii U", "wii ?u"), ("Nintendo Wii", "wii|rvl"), ("Nintendo 3DS", "(nintendo )?3ds|ctr"), ("Nintendo DS", "nintendo ds|nds|ntr"),
        ("Nintendo Switch", "nintendo switch"), ("Nintendo Virtual Boy", "virtual boy"), ("Nintendo Entertainment System", "nintendo entertainment system|nes|famicom"),
        ("Sony PSP", "play ?station portable|psp"), ("Sony PS Vita", "ps ?vita|play ?station vita"), ("Sony PlayStation 4", "play ?station ?4|ps4"), ("Sony PlayStation 3", "play ?station ?3|ps3"),
        ("Sony PlayStation 2", "play ?station ?2|ps2"), ("Sony PlayStation", "play ?station( ?(1|one))?|ps1|psx|psone"), ("Microsoft Xbox 360", "xbox ?360|x360"), ("Microsoft Xbox", "xbox"),
        ("Sega 32X", "sega 32x|32x"), ("Sega Mega-CD", "mega[ -]?cd|sega cd"), ("Sega Game Gear", "game gear"), ("Sega Master System", "master system"), ("Sega Mega Drive", "mega ?drive|sega genesis|genesis"),
        ("Sega Saturn", "sega saturn|saturn"), ("Sega Dreamcast", "dreamcast"), ("NEC PC Engine", "pc[ -]engine|turbo ?grafx( ?-?16)?"), ("Atari 2600", "atari 2600|atari vcs"), ("Atari 7800", "atari 7800"),
        ("Atari Lynx", "atari lynx"), ("Atari Jaguar", "atari jaguar"), ("Panasonic 3DO", "3do"), ("Commodore 64", "commodore 64|c64"), ("Commodore Amiga", "amiga"), ("Mattel Intellivision", "intellivision"),
        ("GCE Vectrex", "vectrex"), ("PC", "pc( cd-?rom)?|windows|dos|cd-?rom")
    }.Select(one => (one.Item1, new Regex($@"(?<![\p{{L}}\p{{N}}])(?:{one.Item2})(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))];

    // Console: one of ours, "PC", or null when nobody knows. A manual that names another console is another one, and one that names none is shown, because
    // the player reads its title before it is loaded.
    internal static bool Fits(string manual, string game, string? console)
    {
        var (left, named) = Bare(manual);
        var (ours, own) = Bare(NameKey.Short(game));
        // "Sonic the Hedgehog Genesis Manual GBA" names two, and one of them belongs to the title of another game. Of a scan "CD-ROM" says nothing.
        if (console != null && named.Except(own).Any(one => one != console && (one != "PC" || console == "PC"))) return false;
        return NameKey.Of(ours) is { Length: > 0 } key && key == NameKey.Of(left);
    }

    internal static bool Names(string manual, string console) => Bare(manual).Named.Contains(console);

    private static (string Left, List<string> Named) Bare(string title)
    {
        List<string> named = [];
        // "IM-DOL-GMSP-FRA": the code says the console, too, and it goes as a whole.
        var codes = string.Join(' ', Code().Matches(title).Select(match => match.Value));
        title = Code().Replace(title, " ");
        foreach (var (console, words) in Consoles)
        {
            if (words.IsMatch(title) || words.IsMatch(codes)) named.Add(console);
            (title, codes) = (words.Replace(title, " "), words.Replace(codes, " "));
        }
        title = Noise().Replace(Brackets().Replace(title, " "), " ");
        // "Huge Adventure, The" and "The Huge Adventure" have one key already. A maker in front stays: it can be a part of the title.
        return (title, named);
    }

    // For the question: only words that everybody writes in the same way. Numbers are left to Fits, because "2" can be "II".
    internal static string[] Words(string game) => [.. Word().Matches(NameKey.Short(game)).Select(match => match.Value).Where(word => word.Length > 1 && !word.All(char.IsDigit) && !Numbers().IsMatch(word))
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(8)];

    // The title knows it better: the archive says "eng" for many that nobody looked at, also for those of Japan. Said: "eng", "English" or nothing.
    internal static string? Language(string? said, string title) => (French().IsMatch(title) ? "fr" : German().IsMatch(title) ? "de" : ManualFiles.Language(title))
        ?? said?.ToLowerInvariant() switch { null => null, "fre" => "fr", "dut" => "nl", "kor" => "ko", "chi" => "zh", _ => ManualFiles.Language(said) };

    [GeneratedRegex(@"\([^()]*\)|\[[^\[\]]*\]")] private static partial Regex Brackets();
    // IM-DOL-GMSP-FRA, AGB-BPEJ-JPN-2, BCES-00569, SLUS-00152.
    [GeneratedRegex(@"\b(?:IM-)?[A-Z]{3,4}-[A-Z0-9]{3,5}(?:-[A-Z0-9]{1,4})*\b")] private static partial Regex Code();
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:instructions?|user'?s?|reference|owner'?s?|game|complete|full|original|official)?\s*(?:manuals?|booklet|instructions?|spielanleitung|anleitung|handbuch|mode d['’]emploi|notice|libretto|manuale)(?:\s+(?:scans?|print files))?(?![\p{L}\p{N}])|(?<![\p{L}\p{N}])(?:nintendo|sony|sega|microsoft|pdf|\d{3}\s?dpi|scans?|ntsc|pal|usa|us|uk|eu|eur|ukv|jp|jpn|kor|ger|fra|europe|france|germany|japan|japanese|english|german|french|spanish|italian|korean|deutsch)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Noise();
    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Word();
    [GeneratedRegex(@"^(?:ii|iii|iv|vi|vii|viii|ix|the|and|of|der|die|das)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Numbers();
    [GeneratedRegex(@"mode d['’]emploi", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex French();
    [GeneratedRegex(@"anleitung|handbuch", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex German();
}
