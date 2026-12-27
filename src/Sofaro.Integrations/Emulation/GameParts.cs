using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Sofaro.Integrations.Achievements;

namespace Sofaro.Integrations.Emulation;

// One game can be many files: discs, sides of a tape, tracks beside their list.
internal static partial class GameParts
{
    private const long LongestList = 1024 * 1024;

    // The files that belong to another one. Lists that cannot be read are reported, their tracks are then recognised by name only.
    internal static HashSet<string> Belonging(IReadOnlyCollection<string> files, Action<string> unreadable)
    {
        var parts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (EmulationData.Extension(file) is "cue" or "gdi" or "m3u" or "m3u8" or "toc")
            {
                try { parts.UnionWith(Listed(file).Where(part => !part.Equals(file, StringComparison.OrdinalIgnoreCase))); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { unreadable(file); }
            }
            string[] owners = EmulationData.Extension(file) switch
            {
                "bin" or "img" or "iso" => [".cue", ".ccd", ".toc"],
                "mdf" => [".mds"],
                _ => []
            };
            if (owners.Any(owner => all.Contains(Path.ChangeExtension(file, owner)))) parts.Add(file);
        }
        // The first disc or side stands for the game.
        foreach (var set in files.Where(file => !parts.Contains(file) && Part().IsMatch(Path.GetFileName(file))).ToLookup(Whole, StringComparer.OrdinalIgnoreCase))
            parts.UnionWith(set.OrderBy(Order, StringComparer.OrdinalIgnoreCase).Skip(1));
        return parts;
    }

    // A file that only names or describes others. What it says about its game follows from them.
    internal static bool IsList(string file) => EmulationData.Extension(file) is "cue" or "gdi" or "m3u" or "m3u8" or "toc" or "ccd" or "mds";

    // The files that belong to it, those of a disc in a list of discs too. They need not be there. Throws like every reading of a file.
    internal static IEnumerable<string> Members(string list) => Members(list, 0).Distinct(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Members(string list, int depth)
    {
        string[] own = EmulationData.Extension(list) switch
        {
            "ccd" => [Path.ChangeExtension(list, ".img"), Path.ChangeExtension(list, ".sub")],
            "mds" => [Path.ChangeExtension(list, ".mdf")],
            // One that lies only in the cloud is not loaded for this. That is an error and no answer, so it is asked again.
            _ => new FileInfo(list) is not { Exists: true } there ? [] : IsInCloud(there) ? throw new IOException($"{there.Name} is not on this PC.") : [.. Listed(list).Where(part => !part.Equals(list, StringComparison.OrdinalIgnoreCase)).Take(200)]
        };
        foreach (var part in own)
        {
            yield return part;
            if (depth < 2 && IsList(part)) foreach (var inner in Members(part, depth + 1)) yield return inner;
        }
    }

    // Somebody has renamed a disc, and its .cue still names the old file: no emulator opens that. The disc of the same name beside it is opened instead, where its console takes one.
    internal static string Opens(string file, ConsoleInfo system)
    {
        if (EmulationData.Extension(file) != "cue") return file;
        try
        {
            if (Listed(file).ToArray() is not { Length: 1 } named || File.Exists(named[0])) return file; // With several tracks the music would be missing.
            return new[] { "bin", "img", "iso" }.Where(system.Extensions.Contains).Select(ending => Path.ChangeExtension(file, ending)).FirstOrDefault(File.Exists) ?? file;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return file; }
    }

    // Changes as soon as one of its files comes, goes or changes. The list itself stays the same then. Null for a file that is no list.
    internal static string? Stamp(string file)
    {
        if (!IsList(file)) return null;
        var all = string.Join('\n', Members(file).Select(part => new FileInfo(part) is { Exists: true } there ? $"{part}|{there.Length}|{there.LastWriteTimeUtc.Ticks}" : $"{part}|-"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(all)))[..16];
    }

    // The last two have no name in .NET: "recall on open" and "recall on data access".
    private const FileAttributes InCloud = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    // Only its name is on this PC, the rest in OneDrive or another cloud. Opening it would load all of it.
    internal static bool IsInCloud(FileInfo file) => (file.Attributes & InCloud) != 0;

    // All discs of the game that this one stands for, in their order. Only itself when it is the only one.
    internal static string[] Discs(IReadOnlyCollection<string> files, string first)
    {
        if (!IsPart(Path.GetFileName(first))) return [first];
        var tracks = files.Where(file => EmulationData.Extension(file) is "cue" or "gdi" or "toc").SelectMany(Listed).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Whatever a disc is stored as. Its tracks and small files beside it are none.
        string[] discs = ["cue", "gdi", "iso", "gcm", "gcz", "ciso", "wbfs", "chd", "rvz", "cso", "ccd", "mds", "pbp", "bin", "img"];
        string Name(string file) => Path.ChangeExtension(Whole(file), null);
        return [.. files.Where(file => IsPart(Path.GetFileName(file)) && discs.Contains(EmulationData.Extension(file)) && !tracks.Contains(file) && Name(file).Equals(Name(first), StringComparison.OrdinalIgnoreCase)).OrderBy(Order, StringComparer.OrdinalIgnoreCase)];
    }

    // Every track lies in its file as it is on the disc.
    internal static bool IsPlain(string cue) => SmallFile.Decode(File.ReadAllBytes(cue)).Split('\n', '\r').Where(line => Track().IsMatch(line)).All(line => line.TrimEnd().EndsWith(" BINARY", StringComparison.OrdinalIgnoreCase));

    internal static bool IsCapital(string cue) => SmallFile.Decode(File.ReadAllBytes(cue)).Split('\n', '\r').Select(line => line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries) is [var word, ..] ? word : "")
        .All(word => word == word.ToUpperInvariant() || word.ToUpperInvariant() is not ("FILE" or "TRACK" or "INDEX" or "PREGAP" or "POSTGAP"));

    internal static bool IsPart(string name) => Part().IsMatch(name);

    internal static IEnumerable<string> Listed(string list) => Named(list).Where(part => IsReachable(part, list));

    // It, or a list in it, names a file that Listed leaves out.
    internal static bool LeadsAway(string list) => IsList(list) && File.Exists(list) && EmulationData.Extension(list) is not ("ccd" or "mds") &&
        (Named(list).Any(part => !IsReachable(part, list)) || Members(list).Any(part => IsList(part) && File.Exists(part) && EmulationData.Extension(part) is not ("ccd" or "mds") && Named(part).Any(inner => !IsReachable(inner, part))));

    private static IEnumerable<string> Named(string list)
    {
        var folder = Path.GetDirectoryName(list)!;
        if (new FileInfo(list).Length > LongestList) yield break;
        var kind = EmulationData.Extension(list);
        foreach (var line in SmallFile.Decode(File.ReadAllBytes(list)).Split('\n', '\r'))
        {
            var name = kind switch
            {
                "cue" or "toc" => Track().Match(line) is { Success: true } file ? file.Groups[1].Value : null,
                "gdi" => DreamcastTrack().Match(line) is { Success: true } track ? track.Groups[1].Value : null,
                // Some emulators allow a label behind the name.
                _ => line.TrimStart().StartsWith('#') ? null : line.Split('|')[0]
            };
            if (name?.Trim().Trim('"') is not { Length: > 0 } part) continue;
            string full;
            try { full = Path.GetFullPath(Path.Combine(folder, part.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar))); }
            catch (ArgumentException) { continue; }
            yield return full;
        }
    }

    // A list is the file of a stranger. Only asking whether a file on a server is there makes Windows talk to that server, and it can send the login along. So a name on a server counts
    // only when the list lies on the same share. Names of devices never do. Another drive is fine. Compares only the text, nothing is asked.
    internal static bool IsReachable(string full, string list)
    {
        if (!OperatingSystem.IsWindows()) return true;
        if (full.Length > 2 && char.IsAsciiLetter(full[0]) && full[1] == ':' && full[2] == '\\') return true;
        return full.StartsWith(@"\\", StringComparison.Ordinal) && full.Length > 2 && full[2] is not ('?' or '.') &&
            Path.GetPathRoot(full) is { Length: > 2 } share && share.Equals(Path.GetPathRoot(Path.GetFullPath(list)), StringComparison.OrdinalIgnoreCase);
    }

    // Two parts are the same game when everything but the number is equal. Spaces are not: "Gauntlet II (Side 1)", "Gauntlet II(Side 2)".
    // Each disc can lie in a folder of its own.
    private static string Whole(string file) => Part().Replace(file, "").Replace(" ", "");

    private static string Order(string file) => Digits().Replace(Part().Match(Path.GetFileName(file)).Value.Replace(" ", ""), number => number.Value.PadLeft(4, '0'));

    [GeneratedRegex(@"[\(\[](disc|disk|diskette|floppy|cd|side|tape|track)(\s*\d+|\s+[a-z])\b[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)] private static partial Regex Part();
    [GeneratedRegex(@"\d+")] private static partial Regex Digits();
    [GeneratedRegex("""^\s*(?:FILE|DATAFILE|AUDIOFILE)\s+("[^"]+"|\S+)""", RegexOptions.IgnoreCase)] private static partial Regex Track();
    [GeneratedRegex("""^\s*\d+\s+\d+\s+\d+\s+\d+\s+("[^"]+"|\S+)""")] private static partial Regex DreamcastTrack();
}
