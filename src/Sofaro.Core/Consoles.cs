using System.Text;

namespace Sofaro.Core;

// The order of the consoles: by maker, the newest one first. What nobody here knows comes last, by its name.
public static class Consoles
{
    // A game that names no console starts on this PC, as on the shelf.
    public const string Pc = "PC";

    public static string Of(Game game) => game.Console ?? Pc;

    // Whose case it lies in: a port in that of the game it was made from.
    public static string CaseOf(Game game) => game.Original ?? Of(game);

    // What the player reads. "Recompilation" stands in every library that is saved, and the main menu calls the same world Recompiled.
    public static string Shown(string console) => console == PriorGame.Recompilation ? "Recompiled" : console;

    // One row is one console with every name it has. The maker may stand before each of them.
    // The order of Lumen for the large makers, the rest after them.
    private static readonly string[][] Known =
    [
        [Pc, "Windows"], ["Recompilation"],
        // Nintendo
        ["Nintendo Switch 2", "Switch 2"], ["Nintendo Switch", "Switch"], ["Wii U"], ["Nintendo 3DS", "3DS", "New Nintendo 3DS"], ["Wii"],
        ["Nintendo DS", "DS", "NDS", "Nintendo DSi", "DSi"], ["Pokémon mini"], ["GameCube", "GC", "NGC"], ["Game Boy Advance", "GBA"],
        ["Game Boy Color", "Game Boy Colour", "GBC"], ["Nintendo 64", "N64"], ["Virtual Boy", "VB"], ["Satellaview"],
        ["Super Nintendo Entertainment System", "Super Entertainment System", "Super Nintendo", "SNES", "Super NES", "Super Famicom", "SFC"], ["Game Boy", "GB"],
        ["Family Computer Disk System", "Famicom Disk System", "FDS"], ["Nintendo Entertainment System", "Entertainment System", "NES", "Famicom", "Family Computer"],
        ["Game & Watch"],
        // Sony
        ["PlayStation 5", "PS5"], ["PlayStation 4", "PS4"], ["PS Vita", "PlayStation Vita", "Vita"], ["PlayStation 3", "PS3"], ["PSP", "PlayStation Portable"],
        ["PlayStation 2", "PS2"], ["PlayStation", "PlayStation 1", "PS1", "PSX"],
        // Microsoft
        ["Xbox Series", "Xbox Series X", "Xbox Series X/S"], ["Xbox One"], ["Xbox 360"], ["Xbox"],
        // Sega
        ["Dreamcast"], ["Naomi 2"], ["Naomi"], ["Saturn"], ["32X"], ["Mega-CD", "Sega CD"], ["Game Gear", "GG"], ["Mega Drive", "Genesis", "Mega Drive/Genesis"],
        ["Master System", "Mark III", "SMS"], ["SG-1000"],
        // Atari
        ["Jaguar CD"], ["Jaguar"], ["Lynx"], ["7800"], ["Atari ST"], ["5200"], ["2600", "VCS"],
        // NEC
        ["PC-FX"], ["SuperGrafx", "PC Engine SuperGrafx"], ["PC Engine CD", "TurboGrafx-CD"], ["PC Engine", "TurboGrafx 16", "PC Engine/TurboGrafx 16"],
        // SNK and Bandai
        ["Neo Geo Pocket Color", "NGPC"], ["Neo Geo Pocket", "NGP"], ["Neo Geo CD"], ["Neo Geo", "Neo Geo AES", "Neo Geo MVS"],
        ["WonderSwan Color"], ["WonderSwan"],
        // One console each
        ["3DO"], ["CD-i"], ["ColecoVision"], ["Vectrex"], ["Intellivision"], ["Odyssey 2", "Videopac"],
        // Computers and arcades
        ["Amiga CD32"], ["Amiga"], ["MSX2"], ["MSX", "MSX1"], ["CPC"], ["Commodore 64", "C64"], ["ZX Spectrum", "Spectrum"], ["VIC-20"], ["DOS", "MS-DOS"], ["ScummVM"],
        ["Arcade", "MAME", "FinalBurn Neo", "FBNeo"], ["Sammy Atomiswave", "Atomiswave"]
    ];

    private static readonly string[] Makers = ["nintendo", "sony", "microsoft", "sega", "atari", "nec", "snk", "bandai", "panasonic", "philips", "coleco", "gce", "mattel",
        "magnavox", "commodore", "amstrad", "sinclair"];

    private static readonly Dictionary<string, int> Places = Known.SelectMany((names, place) => names.Select(name => (Key: Key(name), place)))
        .DistinctBy(one => one.Key).ToDictionary(one => one.Key, one => one.place, StringComparer.Ordinal);

    // One name for each console.
    public static IEnumerable<string> AllNames => Known.Select(names => names[0]);

    public static bool Knows(string console) => Place(console) < Known.Length;

    // Two names of the same console stand beside each other.
    public static string[] Order(IEnumerable<string> consoles) =>
        [.. consoles.Distinct(StringComparer.Ordinal).Select(name => (name, Place: Place(name))).OrderBy(one => one.Place)
            .ThenBy(one => one.name, StringComparer.OrdinalIgnoreCase).ThenBy(one => one.name, StringComparer.Ordinal).Select(one => one.name)];

    // Games that lie in one folder most of the time, and that other programs call by the name of the older one. Only for the question "is this the same game?".
    private static readonly Dictionary<int, string> Older = new (string Newer, string Older)[]
    {
        ("Family Computer Disk System", "Nintendo Entertainment System"), ("Neo Geo Pocket Color", "SNK Neo Geo Pocket"), ("WonderSwan Color", "Bandai WonderSwan")
    }.ToDictionary(one => Place(one.Newer), one => one.Older);
    public static string Family(string console) => Older.GetValueOrDefault(Place(console), console);

    // The names of the files with models, as Lumen has them, so a folder of its models fits as it is. All others have the letters of their name.
    private static readonly Dictionary<int, string> Files = new (string File, string Name)[]
    {
        ("pc", Pc), ("nes", "NES"), ("snes", "SNES"), ("n64", "N64"), ("gc", "GameCube"), ("wii", "Wii"), ("wiiu", "Wii U"), ("switch", "Switch"), ("switch2", "Switch 2"),
        ("gb", "GB"), ("gbc", "GBC"), ("gba", "GBA"), ("ds", "DS"), ("3ds", "3DS"), ("ps1", "PS1"), ("ps2", "PS2"), ("ps3", "PS3"), ("ps4", "PS4"), ("ps5", "PS5"),
        ("psp", "PSP"), ("vita", "Vita"), ("xbox", "Xbox"), ("x360", "Xbox 360"), ("xone", "Xbox One"), ("xsx", "Xbox Series"), ("md", "Mega Drive"),
        ("sms", "Master System"), ("gg", "Game Gear"), ("dc", "Dreamcast"), ("saturn", "Saturn"), ("segacd", "Mega-CD"), ("32x", "32X"),
        // Boards of arcade machines: their games stand in the same cabinet.
        ("arcade", "Naomi"), ("arcade", "Naomi 2"), ("arcade", "Sammy Atomiswave")
    }.ToDictionary(one => Place(one.Name), one => one.File);

    // The name of the file for this console, without its ending. Always the same for every name it has, and always safe as a file name.
    public static string File(string console)
    {
        int place = Place(console);
        if (Files.TryGetValue(place, out var file)) return file;
        var key = Key(place < Known.Length ? Known[place][0] : console);
        return key == "" ? "unknown" : key;
    }

    private static int Place(string console)
    {
        var key = Key(console);
        if (Places.TryGetValue(key, out int place)) return place;
        foreach (var maker in Makers)
            if (key.StartsWith(maker, StringComparison.Ordinal) && Places.TryGetValue(key[maker.Length..], out place)) return place;
        return Known.Length;
    }

    private static string Key(string name)
    {
        try { name = name.Normalize(NormalizationForm.FormKD); }
        catch (ArgumentException) { } // Not every string is valid text.
        return string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
    }
}
