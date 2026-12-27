using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Sofaro.Integrations.Discs;

namespace Sofaro.Integrations.Achievements;

/// <summary>The number under which RetroAchievements knows a disc: not the whole disc, but what makes the game. The rules are those of rcheevos (src/hash/rc_hash_disc.c, MIT,
/// © 2018 RetroAchievements.org), written anew in C#. The notice is in Licences/rcheevos-LICENSE.txt.</summary>
public static class DiscHash
{
    private const int Most = 64 << 20;

    /// <summary>On a worker. Console is the number there. Null: nobody can say, for example because it is packed in a way that is not read here. Throws the errors of the disk.</summary>
    public static string? Of(string path, int console, CancellationToken stop)
    {
        // An archive of its own, and it counts as a whole.
        if (console == 41 && Path.GetExtension(path).Equals(".pbp", StringComparison.OrdinalIgnoreCase))
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return file.Length > Most ? null : Convert.ToHexStringLower(MD5.HashData(file));
        }
        try
        {
            using var disc = DiscImage.Open(path);
            if (disc == null) return null;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            bool known = console switch
            {
                9 or 39 => Sega(disc, hash), 12 => PlayStation(disc, hash, "BOOT", "cdrom:", stop), 21 => PlayStation(disc, hash, "BOOT2", "cdrom0:", stop), 41 => Portable(disc, hash, stop),
                40 => Dreamcast(disc, hash, stop), 43 => ThreeDo(disc, hash, stop), 56 => NeoGeo(disc, hash, stop), 76 => PcEngine(disc, hash, stop), _ => false
            };
            return known ? Convert.ToHexStringLower(hash.GetHashAndReset()) : null;
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException) { return null; }
    }

    // The heads of the disc and of the program name the game.
    private static bool Sega(DiscImage disc, IncrementalHash hash)
    {
        var first = disc.Track(1) is { } track ? track.Read(0).Span : default;
        if (first.Length < 512 || !first.StartsWith("SEGADISCSYSTEM  "u8) && !first.StartsWith("SEGA SEGASATURN "u8)) return false;
        hash.AppendData(first[..512]);
        return true;
    }

    // SYSTEM.CNF names the program, and its name counts too: some games differ in nothing else.
    private static bool PlayStation(DiscImage disc, IncrementalHash hash, string key, string drive, CancellationToken stop)
    {
        if (disc.Track(1) is not { } track) return false;
        string name = "";
        (long Sector, long Size)? program = null;
        if (Find(track, "SYSTEM.CNF") is { } start && track.Read(start.Sector).Span is { IsEmpty: false } text)
            foreach (var line in Encoding.Latin1.GetString(text[..^1]).Split('\0')[0].Split('\n'))
            {
                if (!line.StartsWith(key, StringComparison.Ordinal) || line[key.Length..].TrimStart() is not ['=', .. var value]) continue;
                value = value.TrimStart();
                if (value.StartsWith(drive, StringComparison.Ordinal)) value = value[drive.Length..];
                value = value.TrimStart('\\');
                int end = value.AsSpan().IndexOfAny(" \t\r\v\f;");
                name = end < 0 ? value : value[..end];
                if (name.Length > 63) name = name[..63];
                program = Find(track, name);
                break;
            }
        if (program == null && key == "BOOT") (name, program) = ("PSX.EXE", Find(track, "PSX.EXE"));
        if (program is not var (sector, size) || track.Read(sector).Span is not { Length: >= 32 } head) return false;
        // Its own head says how long it is, without this head.
        if (key == "BOOT" && head.StartsWith("PS-X EX"u8)) size = (uint)(BinaryPrimitives.ReadUInt32LittleEndian(head[28..]) + 2048);
        hash.AppendData(Encoding.Latin1.GetBytes(name));
        return Add(track, hash, sector, size, stop);
    }

    private static bool Portable(DiscImage disc, IncrementalHash hash, CancellationToken stop) => disc.Track(1) is { } track &&
        Find(track, @"PSP_GAME\PARAM.SFO") is { } about && Add(track, hash, about.Sector, about.Size, stop) && Find(track, @"PSP_GAME\SYSDIR\EBOOT.BIN") is { } program && Add(track, hash, program.Sector, program.Size, stop);

    private static bool Dreamcast(DiscImage disc, IncrementalHash hash, CancellationToken stop)
    {
        // The game lies in the third track. A disc that was made for a CD has it in the first one with data.
        foreach (var track in new[] { disc.Track(3), disc.Tracks.FirstOrDefault(one => one.Data) })
        {
            if (track == null || track.Read(track.First).Span is not { Length: >= 256 } head || !head.StartsWith("SEGA SEGAKATANA "u8)) continue;
            var name = Encoding.Latin1.GetString(head.Slice(96, 16)).Split(' ', '\t', '\r', '\n')[0];
            if (name.Length == 0 || Find(track, name) is not { } program) return false;
            hash.AppendData(head[..256]);
            // Most of the time the program itself lies in the last track.
            return Add(track.Read(program.Sector).Length > 0 ? track : disc.Tracks[^1], hash, program.Sector, program.Size, stop);
        }
        return false;
    }

    private static bool PcEngine(DiscImage disc, IncrementalHash hash, CancellationToken stop)
    {
        if (disc.Tracks.FirstOrDefault(one => one.Data) is not { } track || track.Read(track.First + 1).Span is not { Length: >= 128 } head) return false;
        if (head[32..].StartsWith("PC Engine CD-ROM SYSTEM"u8))
        {
            hash.AppendData(head.Slice(106, 22));
            return Add(track, hash, track.First + (head[0] << 16 | head[1] << 8 | head[2]), head[3] * DiscImage.Data, stop, whole: true);
        }
        return Find(track, "BOOT.BIN") is { Size: < Most } boot && Add(track, hash, boot.Sector, boot.Size, stop);
    }

    // A list names what is loaded. The programs in it are the game.
    private static bool NeoGeo(DiscImage disc, IncrementalHash hash, CancellationToken stop)
    {
        if (disc.Track(1) is not { } track || Find(track, "IPL.TXT") is not { } list || track.Read(list.Sector).Span is not { Length: >= 1024 } text) return false;
        foreach (var line in Encoding.Latin1.GetString(text[..1023]).Split('\0', '\u001a')[0].Split('\n'))
        {
            int dot = line.IndexOf('.');
            if (dot < 0 || !line.AsSpan(dot).StartsWith(".PRG", StringComparison.OrdinalIgnoreCase)) continue;
            if (Find(track, line[..(dot + 4)]) is not { } program || !Add(track, hash, program.Sector, program.Size, stop)) return false;
        }
        return true;
    }

    // It has a list of files of its own kind.
    private static bool ThreeDo(DiscImage disc, IncrementalHash hash, CancellationToken stop)
    {
        static int Three(ReadOnlySpan<byte> from, int at) => from[at] << 16 | from[at + 1] << 8 | from[at + 2];
        if (disc.Track(1) is not { } track || track.Read(0).Span is not { Length: >= 132 } head || !head.StartsWith((ReadOnlySpan<byte>)[1, 0x5A, 0x5A, 0x5A, 0x5A, 0x5A, 1])) return false;
        long size = Three(head, 0x4D), root = Three(head, 0x65) * size;
        long sector = root / DiscImage.Data;
        for (int i = 0; i < 1000; i++)
        {
            stop.ThrowIfCancellationRequested();
            if (track.Read(sector).Span is not { Length: DiscImage.Data } list) return false;
            int at = list[0x12] << 8 | list[0x13], end = Three(list, 0x0D);
            if (end >= list.Length) return false;
            for (; at < end && at < list.Length - 0x48; at += 0x48 + list[at + 0x43] * 4)
            {
                var name = list.Slice(at + 0x20, 32);
                if (list[at + 3] != 2 || name.IndexOf((byte)0) is var length && !Encoding.Latin1.GetString(length < 0 ? name : name[..length]).Equals("LaunchMe", StringComparison.OrdinalIgnoreCase)) continue;
                long place = (long)Three(list, at + 0x45) * Three(list, at + 0x0D), bytes = Three(list, at + 0x11);
                if (bytes == 0) return false;
                hash.AppendData(head[..132]);
                return Add(track, hash, place / DiscImage.Data, bytes, stop, whole: true);
            }
            int next = list[2] << 8 | list[3];
            if (next == 0xFFFF) return false;
            sector = (root + next * size) / DiscImage.Data;
        }
        return false;
    }

    // A program can say that it is longer than the disc. Then it counts as far as it goes, as there. Whole: that cannot be, so the disc is cut off.
    private static bool Add(DiscTrack track, IncrementalHash hash, long sector, long size, CancellationToken stop, bool whole = false)
    {
        size = Math.Min(size, Most);
        for (long at = 0; at < size; at += DiscImage.Data, sector++)
        {
            stop.ThrowIfCancellationRequested();
            var bytes = track.Read(sector).Span;
            if (bytes.IsEmpty) return at > 0 && !whole;
            hash.AppendData(bytes[..(int)Math.Min(bytes.Length, size - at)]);
        }
        return true;
    }

    // A file of the disc by its way, "FOLDER\FILE". Capitals do not matter, and neither does the number behind the name.
    private static (long Sector, long Size)? Find(DiscTrack track, string path)
    {
        if (track.Read(track.First + 16).Span is not { Length: >= 170 } volume || !volume[1..].StartsWith("CD001"u8)) return null;
        long sector = volume[158] | volume[159] << 8 | volume[160] << 16, size = BinaryPrimitives.ReadUInt32LittleEndian(volume[166..]);
        var parts = path.Split('\\', '/');
        for (int i = 0; i < parts.Length; i++)
        {
            if (Entry(track, sector, size, parts[i]) is not { } found || found.Folder != i < parts.Length - 1) return null;
            (sector, size) = (found.Sector, found.Size);
        }
        return (sector, size);
    }

    private static (long Sector, long Size, bool Folder)? Entry(DiscTrack track, long sector, long size, string name)
    {
        // Some lists do not say how long they are. Then it is one sector.
        for (int i = 0, many = (int)Math.Clamp((size + DiscImage.Data - 1) / DiscImage.Data, 1, 512); i < many; i++)
        {
            var list = track.Read(sector + i).Span;
            for (int at = 0; at + 33 < list.Length && list[at] > 33 && at + list[at] <= list.Length; at += list[at])
            {
                int letters = Math.Min(list[at + 32], list[at] - 33);
                if (Encoding.Latin1.GetString(list.Slice(at + 33, letters)).Split(';')[0].Equals(name, StringComparison.OrdinalIgnoreCase))
                    return (list[at + 2] | list[at + 3] << 8 | list[at + 4] << 16, BinaryPrimitives.ReadUInt32LittleEndian(list[(at + 10)..]), (list[at + 25] & 2) != 0);
            }
        }
        return null;
    }
}
