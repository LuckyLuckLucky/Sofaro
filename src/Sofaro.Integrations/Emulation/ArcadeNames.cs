using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

namespace Sofaro.Integrations.Emulation;

// Arcade games are files with short names. RetroArch's databases (*.rdb) know the real titles and which games a core has.
// Such a file is "RARCHDB\0", eight bytes that do not matter here, then one MessagePack map per game and a nil at the end.
internal static class ArcadeNames
{
    private const long Largest = 256 * 1024 * 1024;
    private const int Start = 16, Deepest = 8;

    // The titles for the wanted short names. A missing or damaged file means fewer titles, never an error.
    internal static Dictionary<string, string> Titles(string file, IReadOnlySet<string> wanted, out bool read)
    {
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        read = Read(file, (game, title) => { if (wanted.Contains(game) && title.Trim().Length > 0) titles.TryAdd(game, title.Trim()); });
        return titles;
    }

    // One per database, as it was read last. The question before every start needs them, and reading one takes most of its time.
    private static readonly ConcurrentDictionary<string, (long Size, DateTime Written, IReadOnlySet<string> Games)> kept = new(StringComparer.OrdinalIgnoreCase);

    // Every short name in the database. Null when it cannot be read to the end, half a list would deny games.
    // The same file by its size and date is not read again.
    internal static IReadOnlySet<string>? Known(string file)
    {
        FileInfo now;
        try
        {
            now = new(file);
            if (!now.Exists) return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        // Taken before reading: a change in between is seen the next time.
        (long size, var written) = (now.Length, now.LastWriteTimeUtc);
        if (kept.TryGetValue(file, out var before) && (before.Size, before.Written) == (size, written)) return before.Games;
        if (All(file) is not { } games) return null;
        kept[file] = (size, written, games);
        return games;
    }

    private static HashSet<string>? All(string file)
    {
        var games = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return Read(file, (game, _) => games.Add(game)) && games.Count > 0 ? games : null;
    }

    private static bool Read(string file, Action<string, string> found)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > Largest) return false;
            var data = File.ReadAllBytes(file);
            if (!data.AsSpan().StartsWith("RARCHDB\0"u8)) return false;
            int at = Start;
            while (data[at] != 0xc0)
            {
                string game = "", title = "";
                for (int left = MapLength(data, ref at); left > 0; left--)
                {
                    var key = Value(data, ref at, 0);
                    var value = Value(data, ref at, 0);
                    if (key.SequenceEqual("rom_name"u8)) game = Encoding.UTF8.GetString(value);
                    else if (key.SequenceEqual("name"u8)) title = Encoding.UTF8.GetString(value);
                }
                // Some games have no file. The extension is always one, but a name can hold a dot.
                if (game.LastIndexOf('.') is > 0 and var dot) found(game[..dot], title);
            }
            return true;
        }
        // Reading past the end is how a cut file shows.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentOutOfRangeException
            or IndexOutOfRangeException or OverflowException) { return false; }
    }

    private static int MapLength(ReadOnlySpan<byte> data, ref int at)
    {
        var type = data[at++];
        return type switch
        {
            >= 0x80 and <= 0x8f => type & 0x0f,
            0xde => Number(data, ref at, 2),
            0xdf => Number(data, ref at, 4),
            _ => throw new InvalidDataException("Not a game")
        };
    }

    // The bytes of a text. Everything else is skipped and gives nothing.
    private static ReadOnlySpan<byte> Value(ReadOnlySpan<byte> data, ref int at, int depth)
    {
        if (depth > Deepest) throw new InvalidDataException("Nested too deeply");
        var type = data[at++];
        switch (type)
        {
            case <= 0x7f or >= 0xe0 or 0xc0 or 0xc2 or 0xc3: return default;
            case >= 0xa0 and <= 0xbf: return Take(data, ref at, type & 0x1f);
            case 0xd9: return Take(data, ref at, Number(data, ref at, 1));
            case 0xda: return Take(data, ref at, Number(data, ref at, 2));
            case 0xdb: return Take(data, ref at, Number(data, ref at, 4));
            case 0xc4: Take(data, ref at, Number(data, ref at, 1)); return default;
            case 0xc5: Take(data, ref at, Number(data, ref at, 2)); return default;
            case 0xc6: Take(data, ref at, Number(data, ref at, 4)); return default;
            case 0xcc or 0xd0: Take(data, ref at, 1); return default;
            case 0xcd or 0xd1: Take(data, ref at, 2); return default;
            case 0xce or 0xd2 or 0xca: Take(data, ref at, 4); return default;
            case 0xcf or 0xd3 or 0xcb: Take(data, ref at, 8); return default;
            case >= 0x80 and <= 0x8f or 0xde or 0xdf:
                at--;
                for (long left = 2L * MapLength(data, ref at); left > 0; left--) Value(data, ref at, depth + 1);
                return default;
            case >= 0x90 and <= 0x9f or 0xdc or 0xdd:
                for (int left = type <= 0x9f ? type & 0x0f : Number(data, ref at, type == 0xdc ? 2 : 4); left > 0; left--) Value(data, ref at, depth + 1);
                return default;
            default: throw new InvalidDataException("Unknown type");
        }
    }

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> data, ref int at, int length)
    {
        var part = data.Slice(at, length);
        at += length;
        return part;
    }

    private static int Number(ReadOnlySpan<byte> data, ref int at, int bytes)
    {
        var part = Take(data, ref at, bytes);
        return bytes switch
        {
            1 => part[0],
            2 => BinaryPrimitives.ReadUInt16BigEndian(part),
            _ => checked((int)BinaryPrimitives.ReadUInt32BigEndian(part))
        };
    }
}
