using Sofaro.Integrations.Covers;

namespace Sofaro.Integrations.Igdb;

// The numbers IGDB has for a console, all compared with its own list on 2026-12-23. Several are one console with two names or
// an extension of it. ScummVM is none: its games are spread over many.
internal static class IgdbConsoles
{
    // By the first collection of libretro, which knows the many names of a console.
    private static readonly Dictionary<string, int[]> Numbers = new(StringComparer.Ordinal)
    {
        ["Nintendo - Nintendo Entertainment System"] = [18, 99, 51], ["Nintendo - Family Computer Disk System"] = [51],
        ["Nintendo - Super Nintendo Entertainment System"] = [19, 58], ["Nintendo - Satellaview"] = [306],
        ["Nintendo - Nintendo 64"] = [4, 416], ["Nintendo - Game Boy"] = [33], ["Nintendo - Game Boy Color"] = [22], ["Nintendo - Game Boy Advance"] = [24],
        ["Nintendo - Nintendo DS"] = [20, 159], ["Nintendo - Nintendo 3DS"] = [37, 137], ["Nintendo - GameCube"] = [21], ["Nintendo - Wii"] = [5],
        ["Nintendo - Wii U"] = [41], ["Nintendo - Virtual Boy"] = [87], ["Nintendo - Pokemon Mini"] = [166],
        ["Sega - Mega Drive - Genesis"] = [29], ["Sega - Master System - Mark III"] = [64], ["Sega - Mega-CD - Sega CD"] = [78, 482], ["Sega - Game Gear"] = [35],
        ["Sega - 32X"] = [30, 482], ["Sega - Saturn"] = [32], ["Sega - Dreamcast"] = [23], ["Sega - SG-1000"] = [84], ["Sega - Naomi"] = [52], ["Atomiswave"] = [52],
        ["Sony - PlayStation"] = [7], ["Sony - PlayStation 2"] = [8], ["Sony - PlayStation 3"] = [9], ["Sony - PlayStation 4"] = [48],
        ["Sony - PlayStation Portable"] = [38], ["Sony - PlayStation Vita"] = [46], ["Microsoft - Xbox"] = [11], ["Microsoft - Xbox 360"] = [12], ["Microsoft - MSX"] = [27, 53],
        ["Atari - 2600"] = [59], ["Atari - 5200"] = [66], ["Atari - 7800"] = [60], ["Atari - Jaguar"] = [62, 410], ["Atari - Lynx"] = [61], ["Atari - ST"] = [63],
        ["Bandai - WonderSwan"] = [57, 123], ["Bandai - WonderSwan Color"] = [123, 57],
        ["NEC - PC Engine - TurboGrafx 16"] = [86, 128, 150], ["NEC - PC Engine CD - TurboGrafx-CD"] = [150], ["NEC - PC-FX"] = [274],
        ["SNK - Neo Geo Pocket"] = [119, 120], ["SNK - Neo Geo Pocket Color"] = [120, 119], ["SNK - Neo Geo CD"] = [136], ["SNK - Neo Geo"] = [80, 79], ["MAME"] = [52, 79],
        ["Commodore - 64"] = [15], ["Commodore - Amiga"] = [16, 114], ["Commodore - VIC-20"] = [71], ["Amstrad - CPC"] = [25], ["Sinclair - ZX Spectrum"] = [26],
        ["Mattel - Intellivision"] = [67], ["Magnavox - Odyssey2"] = [133], ["Coleco - ColecoVision"] = [68], ["GCE - Vectrex"] = [70],
        ["The 3DO Company - 3DO"] = [50], ["Philips - CD-i"] = [117], ["DOS"] = [13]
    };

    internal static int[]? Of(string? console) => LibretroConsoles.Of(console) is { } known ? Numbers.GetValueOrDefault(known[0]) : console?.Trim().ToLowerInvariant() switch
    {
        "nintendo switch" or "switch" => [130],
        "nintendo switch 2" or "switch 2" => [508],
        "sony playstation 5" or "playstation 5" or "ps5" => [167],
        "microsoft xbox one" or "xbox one" => [49],
        _ => null
    };
}
