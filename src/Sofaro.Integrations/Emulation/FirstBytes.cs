using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Sofaro.Integrations.Emulation;

/// <summary>For which console a game file is, by what the console itself looks at when it starts the game: the logo and the checksum of a cartridge, the mark on a disc.
/// It says a console only when that is certain, and null for everything else: many old consoles have no mark at all. A name or an ending is never asked here.</summary>
/// <remarks>Own code after the public descriptions of the formats: Pan Docs (Game Boy), GBATEK (Game Boy Advance, DS), nesdev and SNESdev wiki, segaretro and smspower (Sega),
/// n64brew, ECMA-119 (ISO 9660), the documentation of Dolphin for WIA and RVZ, xboxdevwiki. December 2026.</remarks>
public static class FirstBytes
{
    // Everything a cartridge says about itself lies in here, also with 512 bytes of an old copier in front of it.
    private const int Head = 0x10400;
    private const int Sector = 2048;

    // Reads a piece of the file. Shorter or empty where the file ends. Each piece is its own: an earlier one stays as it is.
    private delegate ReadOnlySpan<byte> Piece(long at, int length);

    /// <summary>The name of the console as in emulation.json. Null: nobody can say. Throws like every reading of a file.</summary>
    public static string? Console(string path)
    {
        var extension = EmulationData.Extension(path);
        if (extension == "zip") return InArchive(path);
        // A list only names the files with the data. That of a Dreamcast game begins with two tracks that say nothing.
        if (extension is "cue" or "gdi") return Tracks(path, extension).Take(3).Select(Part).FirstOrDefault(found => found != null);
        // The discs of one game, or an image beside its description.
        if (extension is "m3u" or "m3u8" or "ccd" or "mds")
        {
            var folder = Path.GetFullPath(Path.GetDirectoryName(path)!) + Path.DirectorySeparatorChar;
            return GameParts.Members(path).Where(part => part.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && EmulationData.Extension(part) is not ("m3u" or "m3u8" or "sub")).Take(3).Select(Part).FirstOrDefault(found => found != null);
        }
        return OfFile(path);

        // One that lies only in the cloud says nothing this time. That is no answer about the game, so it is an error and not null.
        static string? Part(string file) => new FileInfo(file) is not { Exists: true } there ? null
            : GameParts.IsInCloud(there) ? throw new IOException($"{there.Name} is not on this PC.") : Console(file);
    }

    private static string? OfFile(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        return Of((at, length) =>
        {
            if (at < 0 || at >= file.Length) return default;
            var piece = new byte[(int)Math.Min(length, file.Length - at)];
            file.Position = at;
            return piece.AsSpan(0, file.ReadAtLeast(piece, piece.Length, false));
        }, file.Length);
    }

    // Only when one file in it can be the game: a set of an arcade machine has many, and notes lie beside some games.
    private static string? InArchive(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        string? found = null;
        int looked = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length < 1024 || Notes.Contains(EmulationData.Extension(entry.Name))) continue;
            if (++looked > 4) return null;
            var head = new byte[(int)Math.Min(entry.Length, Head)];
            int read;
            using (var inside = entry.Open()) read = inside.ReadAtLeast(head, head.Length, false);
            var one = Of((at, length) => at >= read ? default : head.AsSpan((int)at, (int)Math.Min(length, read - at)), entry.Length);
            // Two games for two consoles, or a game beside something unknown.
            if (one == null || found != null && one != found) return null;
            found = one;
        }
        return found;
    }
    private static readonly HashSet<string> Notes = new(["txt", "nfo", "diz", "url", "html", "htm", "md5", "sfv", "jpg", "png", "pdf", "xml", "json"], StringComparer.Ordinal);

    private static IEnumerable<string> Tracks(string list, string extension)
    {
        var folder = Path.GetDirectoryName(list)!;
        foreach (var line in File.ReadLines(list).Take(200))
        {
            var text = line.Trim();
            int from = text.IndexOf('"'), to = text.LastIndexOf('"');
            string? name = from >= 0 && to > from ? text[(from + 1)..to] : extension == "gdi" && text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 6 } parts ? parts[4] : null;
            if (name == null || extension == "cue" && !text.StartsWith("FILE", StringComparison.OrdinalIgnoreCase)) continue;
            // Never out of the folder of the list. And a track is never a list again: one that names itself would be read without end.
            if (Path.GetFileName(name) == name && !GameParts.IsList(name)) yield return Path.Combine(folder, name);
        }
    }

    private static string? Of(Piece at, long size) => Cartridge(at, size) ?? Disc(at);

    private static bool Says(ReadOnlySpan<byte> here, ReadOnlySpan<byte> mark) => here.StartsWith(mark);

    private static string? Cartridge(Piece at, long size)
    {
        var first = at(0, 0x200);
        if (first.Length < 0x200) return null;
        if (Says(first, "NES\u001a"u8) || Says(first, "UNIF"u8)) return "Nintendo Entertainment System";
        if (Says(first, "FDS\u001a"u8) || Says(first, "\u0001*NINTENDO-HVC*"u8)) return "Nintendo Family Computer Disk System";
        // The three orders in which copiers have written it.
        if (BinaryPrimitives.ReadUInt32BigEndian(first) is 0x80371240 or 0x37804012 or 0x40123780) return "Nintendo 64";
        if (Says(first, "LYNX"u8)) return "Atari Lynx";
        if (Says(first[1..], "ATARI7800"u8)) return "Atari 7800";
        if (Says(first, "COPYRIGHT BY SNK CORPORATION"u8) || Says(first, " LICENSED BY SNK CORPORATION"u8))
            return first[0x23] switch { 0x10 => "SNK Neo Geo Pocket Color", 0 => "SNK Neo Geo Pocket", _ => null };
        if (first[4..].StartsWith(AdvanceLogo) && first[0xB2] == 0x96 && Sum(first[0xA0..0xBD], 0x19) == first[0xBD]) return "Nintendo Game Boy Advance";
        // The checksum of its logo is the same in every game.
        if (BinaryPrimitives.ReadUInt16LittleEndian(first[0x15C..]) == 0xCF56 && Crc16(first[..0x15E]) == BinaryPrimitives.ReadUInt16LittleEndian(first[0x15E..])) return "Nintendo DS";
        if (first[0x104..].StartsWith(BoyLogo) && BoySum(first) == first[0x14D]) return (first[0x143] & 0x80) != 0 ? "Nintendo Game Boy Color" : "Nintendo Game Boy"; // Made for the colours, also when the old one plays it too.
        if (Says(first[0x100..], "NCSD"u8) || Says(first[0x100..], "NCCH"u8)) return "Nintendo 3DS";
        if (Says(first[0x100..], "SEGA 32X"u8)) return "Sega 32X";
        // Some begin one letter later. A disc of the Mega-CD has this mark as well, behind its own.
        if ((Says(first[0x100..], "SEGA"u8) || Says(first[0x101..], "SEGA"u8)) && !Says(first, "SEGA"u8)) return "Sega Mega Drive";
        foreach (int place in new[] { 0x7FF0, 0x3FF0, 0x1FF0 })
            if (at(place, 16) is { Length: 16 } mark && Says(mark, "TMR SEGA"u8))
                return (mark[15] >> 4) switch { 3 or 4 => "Sega Master System", 5 or 6 or 7 => "Sega Game Gear", _ => null };
        if (at(0x2100, 2) is { Length: 2 } mini && Says(mini, "MN"u8) && Says(at(0x21A4, 8), "NINTENDO"u8)) return "Nintendo Pokémon mini";
        return IsSuper(at, size) ? "Super Nintendo Entertainment System" : null;
    }

    private static ReadOnlySpan<byte> BoyLogo => [0xCE, 0xED, 0x66, 0x66, 0xCC, 0x0D, 0x00, 0x0B, 0x03, 0x73, 0x00, 0x83, 0x00, 0x0C, 0x00, 0x0D, 0x00, 0x08, 0x11, 0x1F, 0x88, 0x89, 0x00, 0x0E];
    private static ReadOnlySpan<byte> AdvanceLogo => [0x24, 0xFF, 0xAE, 0x51, 0x69, 0x9A, 0xA2, 0x21, 0x3D, 0x84, 0x82, 0x0A, 0x84, 0xE4, 0x09, 0xAD];

    private static byte BoySum(ReadOnlySpan<byte> first)
    {
        byte sum = 0;
        foreach (byte one in first[0x134..0x14D]) sum = (byte)(sum - one - 1);
        return sum;
    }

    private static byte Sum(ReadOnlySpan<byte> bytes, byte more)
    {
        foreach (byte one in bytes) more += one;
        return (byte)-more;
    }

    private static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xFFFF;
        foreach (byte one in bytes)
        {
            crc ^= one;
            for (int i = 0; i < 8; i++) crc = (ushort)((crc & 1) != 0 ? crc >> 1 ^ 0xA001 : crc >> 1);
        }
        return crc;
    }

    // It has no mark, so several things have to fit together: the checksum and its opposite, the kind of cartridge, a name in letters, and a start inside of the cartridge.
    private static bool IsSuper(Piece at, long size)
    {
        int copier = size % 1024 == 512 ? 512 : 0;
        foreach (int place in new[] { 0x7FC0, 0xFFC0 })
        {
            var header = at(place + copier, 0x40);
            if (header.Length < 0x40) continue;
            int opposite = BinaryPrimitives.ReadUInt16LittleEndian(header[0x1C..]), sum = BinaryPrimitives.ReadUInt16LittleEndian(header[0x1E..]);
            bool letters = true;
            foreach (byte one in header[..21]) letters &= one is >= 0x20 and < 0x7F or >= 0xA1 and <= 0xDF;
            // The first half of the memory map is that of a large or a small cartridge. It has to be the one the header was found in.
            bool map = (header[0x15] & 0xE0) == 0x20 && (header[0x15] & 0xF) is 0 or 1 or 2 or 3 or 5 or 0xA && (header[0x15] & 1) == (place == 0xFFC0 ? 1 : 0);
            if (sum + opposite == 0xFFFF && sum is not (0 or 0xFFFF) && letters && map && header[0x17] is >= 7 and <= 13 && BinaryPrimitives.ReadUInt16LittleEndian(header[0x3C..]) >= 0x8000) return true;
        }
        return false;
    }

    private static string? Disc(Piece at)
    {
        var first = at(0, 0x100);
        if (first.Length < 0x100) return null;
        if (BinaryPrimitives.ReadUInt32BigEndian(first[0x1C..]) == 0xC2339F3D) return "Nintendo GameCube";
        if (BinaryPrimitives.ReadUInt32BigEndian(first[0x18..]) == 0x5D1C9EA3 || Says(first, "WBFS"u8)) return "Nintendo Wii";
        if (Says(first, "RVZ\u0001"u8) || Says(first, "WIA\u0001"u8)) return BinaryPrimitives.ReadUInt32BigEndian(first[0x48..]) switch { 1 => "Nintendo GameCube", 2 => "Nintendo Wii", _ => null };
        if (Says(at(0x10000, 20), "MICROSOFT*XBOX*MEDIA"u8)) return "Microsoft Xbox";
        // A whole sector as it lies on a CD has 2352 bytes: twelve to find it, four with its place, and eight more in the second mode.
        bool raw = Says(first, [0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0]);
        int length = raw ? 2352 : Sector, skip = !raw ? 0 : first[15] == 2 ? 24 : 16;
        var start = first[skip..];
        if (Says(start, "SEGADISCSYSTEM"u8)) return "Sega Mega-CD";
        if (Says(start, "SEGA SEGASATURN"u8)) return "Sega Saturn";
        if (Says(start, "SEGA SEGAKATANA"u8)) return "Sega Dreamcast";
        if (Says(start, "PC-FX:Hu_CD-ROM"u8)) return "NEC PC-FX";
        if (Says(start, [1, 0x5A, 0x5A, 0x5A, 0x5A, 0x5A, 1])) return "Panasonic 3DO";
        if (Says(at(length + skip + 0x20, 24), "PC Engine CD-ROM SYSTEM"u8)) return "NEC PC Engine";
        if (!raw && Says(at(Sector, 16), "PlayStation3"u8)) return "Sony PlayStation 3";

        // ISO 9660: the sixteenth sector says for which system it is, and where the list of files begins.
        var volume = at(16L * length + skip, Sector);
        if (volume.Length < 200) return null;
        if (Says(volume[1..], "CD-I "u8)) return "Philips CD-i";
        if (volume[0] != 1 || !Says(volume[1..], "CD001"u8)) return null;
        var system = Encoding.ASCII.GetString(volume.Slice(8, 32)).TrimEnd(' ', '\0');
        uint list = BinaryPrimitives.ReadUInt32LittleEndian(volume[158..]);
        if (system == "PSP GAME") return "Sony PSP";
        if (system != "PLAYSTATION") return null;
        // The first and the second one have the same mark. Their file for the start tells them apart.
        if (Entry(at((long)list * length + skip, Sector), "SYSTEM.CNF"u8) is not { } place) return null;
        var text = Encoding.ASCII.GetString(at((long)place * length + skip, 512));
        return text.Contains("BOOT2", StringComparison.Ordinal) ? "Sony PlayStation 2" : text.Contains("BOOT", StringComparison.Ordinal) ? "Sony PlayStation" : null;
    }

    // Where a file begins, from the first sector of the list.
    private static uint? Entry(ReadOnlySpan<byte> list, ReadOnlySpan<byte> name)
    {
        for (int at = 0; at + 33 < list.Length && list[at] is > 33 and var length; at += length)
        {
            if (at + length > list.Length) return null;
            int letters = list[at + 32];
            if (letters <= length - 33 && Says(list.Slice(at + 33, letters), name)) return BinaryPrimitives.ReadUInt32LittleEndian(list[(at + 2)..]);
        }
        return null;
    }
}
