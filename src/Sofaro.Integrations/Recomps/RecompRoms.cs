using System.IO.Compression;

namespace Sofaro.Integrations.Recomps;

// The order of the bytes in an N64 file: .z64, .v64 or .n64. The start of the file tells it, the ending is often wrong.
public enum RomOrder { Z64, V64, N64 }

// OtherVersion is the right game in a dump the port does not know, for example from another country.
public enum RomFit { Exact, OtherOrder, OtherVersion }

// Inside is the name within a zip file: ports want the file itself, so it must be unpacked first.
public sealed record RomFound(string File, string? Inside, RomFit Fit, RomOrder? Order);

// Best first. NotChecked are files that may hold the game and could not be looked into.
public sealed record RomAnswer(RomFound[] Found, string[] NotChecked);

// "Which of my files does this port need?" Most ports accept exactly one dump. Only reads, and only when asked:
// the size sorts out nearly everything, and a zip file already names the CRC32 of what is in it.
// The idea is from Lumen 1.5 (RecompRoms.cs). That a wrong dump is told apart by its inner name follows how the
// ports themselves check (N64ModernRuntime, looked at only).
public static class RecompRoms
{
    private const int NameAt = 0x20, NameLength = 20, HeadLength = NameAt + NameLength;
    private static readonly uint[] Table = MakeTable();

    // Null when no dump is known for it. The key of a port is its repository.
    public static RomNeed? For(string repository) => RecompProjects.Find(repository)?.Rom;

    // Files are the player's own ones for that console. Ends at the first file that can be used as it is.
    public static RomAnswer Check(RomNeed need, IEnumerable<string> files, CancellationToken stop)
    {
        List<RomFound> found = [];
        List<string> skipped = [];
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                switch (Path.GetExtension(file).ToLowerInvariant())
                {
                    case ".zip": InZip(need, file, found, stop); break;
                    case ".7z" or ".rar": skipped.Add(file); break;
                    default: Plain(need, file, found, stop); break;
                }
            }
            // A file that is gone, locked or broken says nothing about the others.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException) { skipped.Add(file); }
            if (found.Count > 0 && found[^1] is { Fit: RomFit.Exact, Inside: null }) break;
        }
        return new([.. found.OrderBy(f => f.Fit).ThenBy(f => f.Inside != null)], [.. skipped]);
    }

    private static void Plain(RomNeed need, string file, List<RomFound> found, CancellationToken stop)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length == need.Size && Compare(need, stream, null, stop) is { } fit) found.Add(new(file, null, fit.Fit, fit.Order));
    }

    private static void InZip(RomNeed need, string file, List<RomFound> found, CancellationToken stop)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var entry in zip.Entries.Where(entry => entry.Length == need.Size))
        {
            stop.ThrowIfCancellationRequested();
            using var content = entry.Open();
            if (Compare(need, content, entry.Crc32, stop) is { } fit) found.Add(new(file, entry.FullName, fit.Fit, fit.Order));
        }
    }

    // known is the CRC32 of the bytes as they are, when somebody else already worked it out.
    private static (RomFit Fit, RomOrder? Order)? Compare(RomNeed need, Stream stream, uint? known, CancellationToken stop)
    {
        // A multiple of four, so every group of bytes lies in one piece.
        var buffer = new byte[256 * 1024];
        int read = stream.ReadAtLeast(buffer, buffer.Length, false);
        var order = Order(buffer.AsSpan(0, read));
        uint crc = uint.MaxValue;
        Turn(buffer.AsSpan(0, read), order);
        bool sameGame = read >= HeadLength && Name(buffer) == need.Name;
        if (known is { } done && order is null or RomOrder.Z64) crc = ~done;
        else
            for (; read > 0; read = stream.ReadAtLeast(buffer, buffer.Length, false), Turn(buffer.AsSpan(0, read), order))
            {
                stop.ThrowIfCancellationRequested();
                foreach (var b in buffer.AsSpan(0, read)) crc = Table[(byte)(crc ^ b)] ^ (crc >> 8);
            }
        if (~crc == need.Crc32) return (order is null or RomOrder.Z64 ? RomFit.Exact : RomFit.OtherOrder, order);
        return sameGame ? (RomFit.OtherVersion, order) : null;
    }

    // Every N64 file starts with 80 37 12 40. Null for the files of other consoles.
    private static RomOrder? Order(ReadOnlySpan<byte> start) =>
        start.StartsWith<byte>([0x80, 0x37, 0x12, 0x40]) ? RomOrder.Z64
        : start.StartsWith<byte>([0x37, 0x80, 0x40, 0x12]) ? RomOrder.V64
        : start.StartsWith<byte>([0x40, 0x12, 0x37, 0x80]) ? RomOrder.N64 : null;

    // Into the order of .z64, in memory only.
    private static void Turn(Span<byte> bytes, RomOrder? order)
    {
        int group = order switch { RomOrder.V64 => 2, RomOrder.N64 => 4, _ => 0 };
        if (group == 0) return;
        for (int i = 0; i + group <= bytes.Length; i += group) bytes.Slice(i, group).Reverse();
    }

    private static string Name(byte[] start) => System.Text.Encoding.ASCII.GetString(start, NameAt, NameLength).TrimEnd(' ', '\0');

    private static uint[] MakeTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }
}
