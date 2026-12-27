namespace Sofaro.Integrations.Covers;

// Which parts of the libretro collection belong to a console. Checked against the list of its repositories on 2026-12-22.
internal static class LibretroConsoles
{
    // Collections in the order they are searched, then every name of the console. The maker may stand before each name.
    private static readonly (string[] Collections, string[] Names)[] All =
    [
        (["Nintendo - Game Boy", "Nintendo - Game Boy Color"], ["Game Boy", "GB"]),
        // Games for both were sorted into either of them.
        (["Nintendo - Game Boy Color", "Nintendo - Game Boy"], ["Game Boy Color", "Game Boy Colour", "GBC"]),
        (["Nintendo - Game Boy Advance"], ["Game Boy Advance", "GBA"]),
        (["Nintendo - Nintendo DS", "Nintendo - Nintendo DSi"], ["Nintendo DS", "DS", "NDS", "Nintendo DSi", "DSi"]),
        (["Nintendo - Nintendo 3DS", "Nintendo - Nintendo 3DS Digital"], ["Nintendo 3DS", "3DS", "New Nintendo 3DS"]),
        // Its disks lie in the same folders, like the CDs of the PC Engine.
        (["Nintendo - Nintendo Entertainment System", "Nintendo - Family Computer Disk System"], ["Nintendo Entertainment System", "Entertainment System", "NES", "Famicom", "Family Computer"]),
        (["Nintendo - Family Computer Disk System"], ["Family Computer Disk System", "Famicom Disk System", "FDS"]),
        (["Nintendo - Super Nintendo Entertainment System"], ["Super Nintendo Entertainment System", "Super Entertainment System", "Super Nintendo", "SNES", "Super Famicom", "Super NES"]),
        (["Nintendo - Satellaview"], ["Satellaview"]),
        (["Nintendo - Nintendo 64", "Nintendo - Nintendo 64DD"], ["Nintendo 64", "N64"]),
        (["Nintendo - GameCube"], ["GameCube", "GC", "NGC"]),
        (["Nintendo - Wii"], ["Wii"]),
        (["Nintendo - Wii U"], ["Wii U"]),
        (["Nintendo - Virtual Boy"], ["Virtual Boy", "VB"]),
        (["Nintendo - Pokemon Mini"], ["Pokemon Mini", "Pokémon Mini"]),
        (["Sega - Mega Drive - Genesis"], ["Mega Drive", "Genesis", "Mega Drive/Genesis", "Mega Drive - Genesis"]),
        (["Sega - Master System - Mark III"], ["Master System", "Mark III", "Master System - Mark III", "SMS"]),
        (["Sega - Mega-CD - Sega CD"], ["Mega-CD", "Sega CD", "Mega-CD - Sega CD"]),
        (["Sega - Game Gear"], ["Game Gear", "GG"]),
        (["Sega - 32X"], ["32X"]),
        (["Sega - Saturn"], ["Saturn"]),
        (["Sega - Dreamcast"], ["Dreamcast"]),
        (["Sega - SG-1000"], ["SG-1000"]),
        (["Sega - Naomi", "Sega - Naomi 2", "MAME"], ["Naomi", "Naomi 2"]),
        (["Atomiswave", "MAME"], ["Atomiswave", "Sammy Atomiswave"]),
        (["Atomiswave", "MAME"], ["Atomiswave", "Sammy Atomiswave"]),
        (["Sony - PlayStation"], ["PlayStation", "PS1", "PSX", "PlayStation 1"]),
        (["Sony - PlayStation 2"], ["PlayStation 2", "PS2"]),
        (["Sony - PlayStation 3", "Sony - PlayStation 3 Downloadable"], ["PlayStation 3", "PS3"]),
        (["Sony - PlayStation 4"], ["PlayStation 4", "PS4"]),
        (["Sony - PlayStation Portable"], ["PlayStation Portable", "PSP"]),
        (["Sony - PlayStation Vita"], ["PlayStation Vita", "PS Vita", "Vita"]),
        (["Microsoft - Xbox"], ["Xbox"]),
        (["Microsoft - Xbox 360"], ["Xbox 360"]),
        (["Microsoft - MSX", "Microsoft - MSX2"], ["MSX", "MSX2", "MSX1"]),
        (["Atari - 2600"], ["2600", "VCS"]),
        (["Atari - 5200"], ["5200"]),
        (["Atari - 7800"], ["7800"]),
        (["Atari - Jaguar", "Atari - Jaguar CD"], ["Jaguar", "Jaguar CD"]),
        (["Atari - Lynx"], ["Lynx"]),
        (["Atari - ST"], ["Atari ST"]),
        (["Bandai - WonderSwan", "Bandai - WonderSwan Color"], ["WonderSwan"]),
        (["Bandai - WonderSwan Color", "Bandai - WonderSwan"], ["WonderSwan Color"]),
        (["NEC - PC Engine - TurboGrafx 16", "NEC - PC Engine SuperGrafx", "NEC - PC Engine CD - TurboGrafx-CD"], ["PC Engine", "TurboGrafx 16", "TurboGrafx-16", "PC Engine/TurboGrafx 16", "SuperGrafx"]),
        (["NEC - PC Engine CD - TurboGrafx-CD"], ["PC Engine CD", "TurboGrafx-CD"]),
        (["NEC - PC-FX"], ["PC-FX"]),
        (["SNK - Neo Geo Pocket", "SNK - Neo Geo Pocket Color"], ["Neo Geo Pocket", "NGP"]),
        (["SNK - Neo Geo Pocket Color", "SNK - Neo Geo Pocket"], ["Neo Geo Pocket Color", "NGPC"]),
        (["SNK - Neo Geo CD"], ["Neo Geo CD"]),
        (["SNK - Neo Geo", "FBNeo - Arcade Games", "MAME"], ["Neo Geo", "Neo Geo AES", "Neo Geo MVS"]),
        (["MAME", "FBNeo - Arcade Games"], ["Arcade", "MAME", "FinalBurn Neo", "FBNeo"]),
        (["Commodore - 64"], ["C64", "Commodore 64"]),
        (["Commodore - Amiga", "Commodore - CD32"], ["Amiga", "Amiga CD32"]),
        (["Commodore - VIC-20"], ["VIC-20"]),
        (["Amstrad - CPC"], ["CPC"]),
        (["Sinclair - ZX Spectrum"], ["ZX Spectrum", "Spectrum"]),
        (["Mattel - Intellivision"], ["Intellivision"]),
        (["Magnavox - Odyssey2", "Philips - Videopac"], ["Odyssey 2", "Odyssey2", "Odyssey²", "Videopac"]),
        (["Coleco - ColecoVision"], ["ColecoVision"]),
        (["GCE - Vectrex"], ["Vectrex"]),
        (["The 3DO Company - 3DO"], ["3DO"]),
        (["Philips - CD-i"], ["CD-i"]),
        (["DOS"], ["DOS", "MS-DOS"]),
        (["ScummVM"], ["ScummVM"])
    ];

    private static readonly string[] Makers = ["Nintendo", "Sega", "Sony", "Microsoft", "Atari", "Bandai", "NEC", "SNK", "Commodore",
        "Amstrad", "Sinclair", "Mattel", "Magnavox", "Philips", "Coleco", "GCE", "Panasonic"];

    private static readonly Dictionary<string, string[]> Known = Table();

    private static Dictionary<string, string[]> Table()
    {
        var table = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (collections, names) in All)
        {
            // The name of the collection itself is always understood.
            foreach (var name in (string[])[.. names, collections[0]]) table.TryAdd(NameKey(name), collections);
        }
        return table;
    }

    // Null for a console the collection does not have, like the Switch, and for everything that is no console.
    internal static string[]? Of(string? console)
    {
        if (string.IsNullOrWhiteSpace(console)) return null;
        var key = NameKey(console);
        if (Known.TryGetValue(key, out var found)) return found;
        foreach (var maker in Makers)
            if (key.StartsWith(NameKey(maker), StringComparison.Ordinal) && Known.TryGetValue(key[maker.Length..], out found)) return found;
        return null;
    }

    private static string NameKey(string name) =>
        string.Concat(name.Normalize(System.Text.NormalizationForm.FormKD).Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
}
