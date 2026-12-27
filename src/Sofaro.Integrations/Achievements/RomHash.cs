using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Sofaro.Integrations.Emulation;

namespace Sofaro.Integrations.Achievements;

/// <summary>The number under which RetroAchievements knows a game file. The rules are those of rcheevos (src/hash/rc_hash_rom.c and
/// rc_hash.c, MIT, © 2018 RetroAchievements.org), ported to C#. Its notice is in Licences/rcheevos-LICENSE.txt.
/// Only cartridges and arcade games, discs are read by DiscHash.</summary>
public static class RomHash
{
    private const int Most = 64 << 20; // Of larger files only the beginning counts.
    private enum Kind { Whole, Nes, Snes, PcEngine, Lynx, Atari7800, N64, Ds, Arcade }

    // Our name, the number of the console there, and how its files are read.
    private static readonly Dictionary<string, (int Id, Kind Kind)> Known = new(StringComparer.Ordinal)
    {
        ["Sega Mega Drive"] = (1, Kind.Whole), ["Nintendo 64"] = (2, Kind.N64), ["Super Nintendo Entertainment System"] = (3, Kind.Snes), ["Nintendo Game Boy"] = (4, Kind.Whole),
        ["Nintendo Game Boy Advance"] = (5, Kind.Whole), ["Nintendo Game Boy Color"] = (6, Kind.Whole), ["Nintendo Entertainment System"] = (7, Kind.Nes), ["Nintendo Family Computer Disk System"] = (81, Kind.Nes), ["NEC PC Engine"] = (8, Kind.PcEngine),
        ["Sega 32X"] = (10, Kind.Whole), ["Sega Master System"] = (11, Kind.Whole), ["Atari Lynx"] = (13, Kind.Lynx), ["SNK Neo Geo Pocket"] = (14, Kind.Whole), ["SNK Neo Geo Pocket Color"] = (14, Kind.Whole), ["Sega Game Gear"] = (15, Kind.Whole),
        ["Atari Jaguar"] = (17, Kind.Whole), ["Nintendo DS"] = (18, Kind.Ds), ["Magnavox Odyssey 2"] = (23, Kind.Whole), ["Nintendo Pokémon mini"] = (24, Kind.Whole), ["Atari 2600"] = (25, Kind.Whole),
        ["Arcade"] = (27, Kind.Arcade), ["Nintendo Virtual Boy"] = (28, Kind.Whole), ["Sega SG-1000"] = (33, Kind.Whole), ["Mattel Intellivision"] = (45, Kind.Whole), ["GCE Vectrex"] = (46, Kind.Whole),
        ["Atari 7800"] = (51, Kind.Atari7800), ["Bandai WonderSwan"] = (53, Kind.Whole), ["Bandai WonderSwan Color"] = (53, Kind.Whole)
    };

    // The SuperGrafx is one list with the PC Engine there.
    private static string Same(string console) => console == "NEC SuperGrafx" ? "NEC PC Engine" : console;

    // The endings of the files of each console, as the search for games has them.
    private static readonly Lazy<Dictionary<string, string[]>> Endings = new(() => EmulationData.Load().Systems.ToDictionary(one => one.Name, one => one.Extensions, StringComparer.Ordinal));

    // The number of the console in their list. Null when its files are not recognised this way.
    public static int? Console(string console) => Known.TryGetValue(Same(console), out var known) ? known.Id : null;

    // The file is not read, only its name counts.
    internal static bool OnlyName(string console) => Known.TryGetValue(Same(console), out var known) && known.Kind == Kind.Arcade;

    // On a worker. Null when nobody can say: another console, an archive with several files, or a file that is none of this console.
    // Throws the errors of the disk.
    public static string? Of(string file, string console, CancellationToken stop)
    {
        if (!Known.TryGetValue(Same(console), out var known)) return null;
        // The cores take the right files from the name, so the name is all that counts.
        if (known.Kind == Kind.Arcade) return Hex(MD5.HashData(Encoding.UTF8.GetBytes(ArcadeName(file))));
        var ending = Path.GetExtension(file).ToLowerInvariant();
        if (ending is ".7z" or ".rar") return null;
        if (ending != ".zip")
        {
            using var rom = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
            return Read(known.Kind, new(() => rom, rom.Length, stop));
        }
        try
        {
            using var zip = ZipFile.OpenRead(file);
            // The game itself. What else lies in such archives are notes, pictures, saves and patches. So first what this console plays, and when
            // there is none of it, whatever is left.
            var files = zip.Entries.Where(entry => entry.Length > 0 && !entry.Name.StartsWith('.') && !entry.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal)).ToArray();
            var endings = Endings.Value.GetValueOrDefault(Same(console)) ?? [];
            ZipArchiveEntry[] games = [.. files.Where(entry => endings.Contains(Path.GetExtension(entry.Name).TrimStart('.').ToLowerInvariant()))];
            if (games.Length == 0) games = [.. files.Where(entry => Path.GetExtension(entry.Name).ToLowerInvariant() is not (".txt" or ".nfo" or ".diz" or ".xml" or ".dat" or ".jpg" or ".png" or ".url" or ".html"))];
            return games is [var game] ? Read(known.Kind, new(game.Open, game.Length, stop)) : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static string? Read(Kind kind, Source rom)
    {
        switch (kind)
        {
            case Kind.N64: return N64(rom);
            case Kind.Ds: return Ds(rom);
        }
        var data = rom.At(0, (int)Math.Min(rom.Length, Most));
        int cut = kind switch
        {
            Kind.Nes when data.Length > 16 && (data.AsSpan().StartsWith("NES\x1a"u8) || data.AsSpan().StartsWith("FDS\x1a"u8)) => 16,
            Kind.Snes when data.Length % 0x2000 == 512 => 512,
            Kind.PcEngine when (data.Length & 512) != 0 => 512,
            Kind.Lynx when data.Length > 64 && data.AsSpan().StartsWith("LYNX\0"u8) => 64,
            Kind.Atari7800 when data.Length > 128 && data.AsSpan(1).StartsWith("ATARI7800"u8) => 128,
            _ => 0
        };
        return Hex(MD5.HashData(data.AsSpan(cut)));
    }

    // The same game exists in three orders of its bytes. All of them give one number.
    private static string? N64(Source rom)
    {
        var data = rom.At(0, (int)Math.Min(rom.Length, Most));
        if (data.Length == 0) return null;
        switch (data[0])
        {
            case 0x80 or 0xE8 or 0x22: break; // As the console reads it, and the two kinds of disks.
            case 0x37:
                for (int i = 0; i + 1 < data.Length; i += 2) (data[i], data[i + 1]) = (data[i + 1], data[i]);
                break;
            case 0x40:
                for (int i = 0; i + 3 < data.Length; i += 4) data.AsSpan(i, 4).Reverse();
                break;
            default: return null;
        }
        return Hex(MD5.HashData(data));
    }

    // Only the parts that make the game: the header, both programs and the icon with its titles.
    private static string? Ds(Source rom)
    {
        long from = 0;
        var header = rom.At(0, 512);
        if (header.Length < 512) return null;
        // Some copies carry the header of a flash card in front.
        if (header.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x2E, 0, 0, 0xEA]) && header.AsSpan(0xB0).StartsWith((ReadOnlySpan<byte>)[0x44, 0x46, 0x96, 0]))
        {
            from = 512;
            header = rom.At(from, 512);
            if (header.Length < 512) return null;
        }
        uint Number(int at) => BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(at));
        var (first, firstSize, second, secondSize, icon) = (Number(0x20), Number(0x2C), Number(0x30), Number(0x3C), Number(0x68));
        if ((ulong)firstSize + secondSize > 16 << 20) return null; // Not a game of this console.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        hash.AppendData(header.AsSpan(0, 0x160));
        foreach (var (at, size) in new[] { (first, firstSize), (second, secondSize) })
        {
            var part = rom.At(from + at, (int)size);
            if (part.Length < size) return null; // The file is cut off.
            hash.AppendData(part);
        }
        // A short icon is filled up with zeros.
        var titles = new byte[0xA00];
        rom.At(from + icon, titles.Length).CopyTo(titles, 0);
        hash.AppendData(titles);
        return Hex(hash.GetHashAndReset());
    }

    // Folders by which FinalBurn Neo knows that a file is not an arcade game but one of a console.
    private static readonly HashSet<string> Folders = new(StringComparer.Ordinal) { "nes", "fds", "sms", "msx", "ngp", "pce", "chf", "sgx", "tg16", "msx1", "neocd", "coleco", "sg1000", "genesis",
        "gamegear", "megadriv", "pcengine", "channelf", "spectrum", "megadrive", "supergrafx", "zxspectrum", "mastersystem", "colecovision" };

    private static string ArcadeName(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return Path.GetFileName(Path.GetDirectoryName(file))?.ToLowerInvariant() is { } folder && Path.HasExtension(file) && Folders.Contains(folder) ? $"{folder}_{name}" : name;
    }

    private static string Hex(byte[] hash) => Convert.ToHexStringLower(hash);

    // A file, or one inside a ZIP. That one can only be read from its beginning on, so it is opened again for a place before.
    private sealed class Source(Func<Stream> open, long length, CancellationToken stop)
    {
        private Stream? stream;
        private long place;

        internal long Length => length;

        // Fewer bytes when the file ends before.
        internal byte[] At(long from, int count)
        {
            count = (int)Math.Clamp(length - from, 0, count);
            if (count == 0) return [];
            if (stream == null || from < place && !stream.CanSeek) (stream, place) = (open(), 0);
            if (stream.CanSeek) stream.Position = from;
            else Skip(from - place);
            var data = new byte[count];
            int read = 0;
            while (read < count)
            {
                stop.ThrowIfCancellationRequested();
                int more = stream.Read(data, read, Math.Min(count - read, 1 << 20));
                if (more == 0) throw new InvalidDataException("The file ends too early");
                read += more;
            }
            place = from + count;
            return data;
        }

        private void Skip(long bytes)
        {
            var away = new byte[1 << 16];
            while (bytes > 0)
            {
                stop.ThrowIfCancellationRequested();
                int read = stream!.Read(away, 0, (int)Math.Min(bytes, away.Length));
                if (read == 0) throw new InvalidDataException("The file ends too early");
                bytes -= read;
            }
        }
    }
}
