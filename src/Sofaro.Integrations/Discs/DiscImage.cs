using System.Globalization;
using System.Text.RegularExpressions;

namespace Sofaro.Integrations.Discs;

/// <summary>One track of a disc. First is the number its first sector has on the whole disc. Read gives the 2048 bytes of data of a sector by that number, empty behind the end.</summary>
internal sealed record DiscTrack(int Number, bool Data, long First, Func<long, ReadOnlyMemory<byte>> Read);

/// <summary>The tracks of a disc that lies on the PC as .iso, .bin, .img, .cue, .gdi or .chd, or as a list of several discs (.m3u, then the first one). Only read, and only the sectors asked for.
/// Null when it is something else. Damaged ones throw InvalidDataException, what is packed in an unknown way NotSupportedException.</summary>
internal sealed partial class DiscImage : IDisposable
{
    public const int Data = 2048;
    // How a sector begins on a CD.
    internal static ReadOnlySpan<byte> Mark => [0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0];

    private readonly List<IDisposable> open = [];
    public DiscTrack[] Tracks { get; private set; } = [];
    public DiscTrack? Track(int number) => Tracks.FirstOrDefault(track => track.Number == number);

    public void Dispose() => open.ForEach(one => one.Dispose());

    public static DiscImage? Open(string path)
    {
        OnlyHere(path);
        var disc = new DiscImage();
        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".m3u": return File.ReadLines(path).Take(50).Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0 && line[0] != '#') is { } first
                    && Path.GetExtension(first).ToLowerInvariant() != ".m3u" && Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, first)) is var disk && Emulation.GameParts.IsReachable(disk, path) ? Open(disk) : null;
                case ".chd": disc.OfChd(path); break;
                case ".cue": disc.OfCue(path); break;
                case ".gdi": disc.OfGdi(path); break;
                case ".iso" or ".bin" or ".img": disc.Tracks = [disc.OfFile(1, true, null, path, 0, 0)]; break;
                default: return null;
            }
            return disc;
        }
        catch
        {
            disc.Dispose();
            throw;
        }
    }

    // A track can lie in the cloud although its list is here. Opening it would load hundreds of megabytes. No answer, so it is asked again.
    private static void OnlyHere(string path)
    {
        if (new FileInfo(path) is { Exists: true } file && Emulation.GameParts.IsInCloud(file)) throw new IOException($"{file.Name} is not on this PC.");
    }

    // How long a sector is in the file and where its data begins. The list can be wrong, so the file itself is asked: at the sixteenth sector a disc says "CD001".
    private static (int Length, int Skip) Layout(Func<long, int, byte[]> at, long size, int? said)
    {
        foreach (int length in new[] { 2352, 2336 })
            if (at(16L * length, 32) is { Length: 32 } head && head.AsSpan().StartsWith(Mark)) return (length, head.AsSpan(25).StartsWith("CD001"u8) ? 24 : 16);
        if (at(16L * Data, 6) is { Length: 6 } iso && iso.AsSpan(1).StartsWith("CD001"u8)) return (Data, 0);
        return said is { } known ? (known, known switch { 2352 => 16, 2336 => 8, _ => 0 }) : size % 2352 == 0 ? (2352, 24) : size % Data == 0 ? (Data, 0) : size % 2336 == 0 ? (2336, 8) : (Data, 0);
    }

    private DiscTrack OfFile(int number, bool data, int? said, string path, long offset, long? first)
    {
        OnlyHere(path);
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
        open.Add(file);
        byte[] At(long place, int count)
        {
            place += offset;
            if (place < 0 || place >= file.Length) return [];
            var bytes = new byte[(int)Math.Min(count, file.Length - place)];
            file.Position = place;
            file.ReadExactly(bytes);
            return bytes;
        }
        var (length, skip) = Layout(At, file.Length - offset, said);
        // A whole sector says itself which one it is.
        long begin = length == Data ? first ?? 0 : Place(At(16L * length, 16)) is { } place ? place - 16 : first ?? 0;
        return new(number, data, begin, sector => At((sector - begin) * length + skip, Data));
    }

    // Minutes, seconds and seventy-fifths, two digits in each byte. The disc itself begins after two seconds.
    private static long? Place(ReadOnlySpan<byte> sector)
    {
        static int Two(byte one) => (one >> 4) * 10 + (one & 15);
        return sector.Length >= 16 && sector.StartsWith(Mark) ? (Two(sector[12]) * 60 + Two(sector[13])) * 75 + Two(sector[14]) - 150 : null;
    }

    // Exactly the file that the list names, also in a folder below it. Another one with the same name beside the list can be another game. Empty: a place that Sofaro does not ask.
    private static string Beside(string list, string name) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(list)!, name.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar))) is var full && Emulation.GameParts.IsReachable(full, list) ? full : "";

    private void OfCue(string path)
    {
        string? file = null;
        List<DiscTrack> tracks = [];
        (int Number, bool Data, int Length)? now = null;
        foreach (var line in File.ReadLines(path).Take(2000).Select(line => line.Trim()))
            if (Cue().Match(line) is { Success: true } named) file = Beside(path, named.Groups[1].Value + named.Groups[2].Value);
            else if (CueTrack().Match(line) is { Success: true } track)
                now = (int.Parse(track.Groups[1].Value, CultureInfo.InvariantCulture), !track.Groups[2].Value.Equals("AUDIO", StringComparison.OrdinalIgnoreCase),
                    int.TryParse(track.Groups[2].Value.Split('/')[^1], CultureInfo.InvariantCulture, out int length) ? length : 2352);
            else if (CueIndex().Match(line) is { Success: true } index && now is { } one && file != null)
            {
                int Part(int i) => int.Parse(index.Groups[i].Value, CultureInfo.InvariantCulture);
                // The sectors before belong to the file but not to the track. All tracks in one file have sectors of the same length in every disc that was seen.
                long before = (Part(1) * 60 + Part(2)) * 75 + Part(3);
                if (File.Exists(file)) tracks.Add(one.Data ? OfFile(one.Number, true, one.Length, file, before * one.Length, before) : new(one.Number, false, before, _ => default));
                now = null;
            }
        Tracks = [.. tracks];
    }

    private void OfGdi(string path) => Tracks = [.. File.ReadLines(path).Take(200).Select(line => Gdi().Match(line.Trim())).Where(found => found.Success && File.Exists(Beside(path, found.Groups[5].Value.Trim('"')))).Select(found =>
    {
        int Part(int i) => int.Parse(found.Groups[i].Value, CultureInfo.InvariantCulture);
        return OfFile(Part(1), Part(3) == 4, Part(4), Beside(path, found.Groups[5].Value.Trim('"')), Part(6), Part(2));
    })];

    private void OfChd(string path)
    {
        var chd = new Chd(path);
        open.Add(chd);
        List<DiscTrack> tracks = [];
        long at = 0;
        foreach (var (mark, text) in chd.Notes)
        {
            if (mark is not ("CHT2" or "CHTR" or "CHGD") || ChdTrack().Match(text) is not { Success: true } found) continue;
            int Part(string name) => found.Groups[name] is { Success: true, Value: var value } ? int.Parse(value, CultureInfo.InvariantCulture) : 0;
            var type = found.Groups["type"].Value;
            // What lies before the track itself is only in the file when it says so.
            long begin = at + (found.Groups["gap"].Value.StartsWith('V') ? Part("pregap") : 0), frames = Part("frames");
            bool data = type != "AUDIO";
            int skip = type switch { "MODE1_RAW" => 16, "MODE2_RAW" => 24, "MODE2" or "MODE2_FORM_MIX" => 8, _ => 0 };
            long first = data && chd.Units > begin && Place(chd.Sector(begin)) is { } place ? place : begin;
            tracks.Add(new(Part("track"), data, first, sector =>
            {
                var bytes = sector < first || sector - first >= frames ? default : chd.Sector(begin + sector - first);
                return bytes.Length < skip + Data ? default : bytes.Slice(skip, Data).ToArray();
            }));
            // Every track is filled up to a whole number of four sectors.
            at += frames + 3 & ~3L;
        }
        if (tracks.Count == 0 && chd.Unit == Data) tracks.Add(new(1, true, 0, sector => chd.Sector(sector).ToArray())); // A DVD has no tracks.
        Tracks = [.. tracks];
    }

    [GeneratedRegex("""^FILE\s+(?:"([^"]+)"|(\S+))""", RegexOptions.IgnoreCase)] private static partial Regex Cue();
    [GeneratedRegex(@"^TRACK\s+(\d{1,2})\s+(\S+)", RegexOptions.IgnoreCase)] private static partial Regex CueTrack();
    [GeneratedRegex(@"^INDEX\s+0*1\s+(\d{1,3}):(\d{1,2}):(\d{1,2})", RegexOptions.IgnoreCase)] private static partial Regex CueIndex();
    [GeneratedRegex("""^(\d{1,2})\s+(\d{1,7})\s+(\d)\s+(\d{4})\s+("[^"]+"|\S+)\s+(\d{1,9})$""")] private static partial Regex Gdi();
    [GeneratedRegex(@"^TRACK:(?<track>\d{1,3}) TYPE:(?<type>\S+) SUBTYPE:\S+ FRAMES:(?<frames>\d{1,9})(?: PAD:\d+)?(?: PREGAP:(?<pregap>\d{1,9}))?(?: PGTYPE:(?<gap>\S+))?")] private static partial Regex ChdTrack();
}
