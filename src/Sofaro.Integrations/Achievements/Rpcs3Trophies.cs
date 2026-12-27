using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Sofaro.Core;

namespace Sofaro.Integrations.Achievements;

/// <summary>Trophies of a PlayStation 3 game, from the files RPCS3 writes at its first start and whenever one is earned. Reads only, and works offline. A game that is one file (.iso) does not
/// say here which trophies are its own. RPCS3 shows its own message while the game runs.</summary>
/// <remarks>Where they lie and what they mean follows the RPCS3 client of SuccessStory by Lacro59 (MIT), the places inside of TROPUSR.DAT are those of RPCS3 (Loader/TROPUSR.h), December 2026.</remarks>
public static partial class Rpcs3Trophies
{
    public const string Console = "Sony PlayStation 3";
    private const uint Mark = 0x818F54AD;
    private const int Largest = 8 << 20, Head = 48, Table = 32, Entry = 16, States = 6;

    // Call it on a worker. Game is its folder, installed the folder "dev_hdd0/game" of RPCS3. Null when it has none, or was never started: then nobody has written a list.
    public static GameAchievements? Read(string game, string installed, DateTimeOffset now, CancellationToken stop)
    {
        if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(installed)) is not { } disk) return null;
        List<string> problems = [];
        List<Listed> list = [];
        List<Earned> earned = [];
        List<string> names = [];
        bool whole = true, complete = true, any = false;
        try
        {
            var sets = Sets(game);
            foreach (var set in sets)
            {
                stop.ThrowIfCancellationRequested();
                if (Folder(Path.Combine(disk, "home"), set) is not { } folder) continue;
                names.Add(set);
                // A collection has a list for each of its games, and all of them count from zero.
                string Id(int number) => sets.Length == 1 ? $"{number}" : $"{set}/{number}";
                whole &= SmallFile.Read(Path.Combine(folder, "TROPCONF.SFM"), "The list of trophies", text => List(text, folder, Id), problems, out var here) && here != null;
                list.AddRange(here ?? []);
                try
                {
                    if (Bytes(Path.Combine(folder, "TROPUSR.DAT")) is not { } bytes) continue;
                    earned.AddRange(EarnedIn(bytes, now, Id));
                    any = true;
                }
                catch (InvalidDataException error)
                {
                    problems.Add($"The earned trophies {error.Message}.");
                    complete = false;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problems.Add("The trophies could not be read.");
            complete = false;
        }
        return names.Count == 0 && problems.Count == 0 ? null
            : LocalAchievements.Join($"rpcs3:{string.Join('+', names)}", whole && list.Count > 0 ? [.. list] : null, earned, !complete ? ProgressState.Unreadable : any ? ProgressState.Read : ProgressState.None, problems);
    }

    // A game brings its trophies in a folder with their own number. A disc has everything one step deeper.
    private static string[] Sets(string game) => [.. new[] { Path.Combine(game, "PS3_GAME", "TROPDIR"), Path.Combine(game, "TROPDIR") }.Where(Directory.Exists).SelectMany(Directory.GetDirectories)
        .Select(folder => Path.GetFileName(folder)).Where(name => Number().IsMatch(name)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).Take(20)];

    // Each user of RPCS3 has trophies of their own. The one who has played last counts.
    private static string? Folder(string home, string set) => !Directory.Exists(home) ? null : Directory.GetDirectories(home).Select(user => Path.Combine(user, "trophy", set)).Where(Directory.Exists)
        .MaxBy(folder => File.GetLastWriteTimeUtc(Path.Combine(folder, "TROPUSR.DAT")));

    private static Listed[] List(string text, string folder, Func<int, string> id)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text.TrimStart('\uFEFF')), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var all = XDocument.Load(reader).Descendants("trophy").Select(one =>
            {
                if (!int.TryParse((string?)one.Attribute("id"), NumberStyles.None, CultureInfo.InvariantCulture, out int number)) throw new InvalidDataException("is damaged");
                var name = ((string?)one.Element("name"))?.Trim();
                return new Listed(id(number), string.IsNullOrEmpty(name) ? $"Trophy {number + 1}" : name, ((string?)one.Element("detail"))?.Trim() ?? "", (string?)one.Attribute("hidden") == "yes",
                    SmallFile.Inside(folder, $"TROP{number:000}.PNG"), null);
            }).DistinctBy(one => one.Id).ToArray();
            return all.Length > 0 ? all : throw new InvalidDataException("is empty");
        }
        catch (XmlException) { throw new InvalidDataException("is damaged"); }
    }

    // A head, then tables, each with entries of the same length. The numbers begin with their largest byte.
    private static List<Earned> EarnedIn(byte[] bytes, DateTimeOffset now, Func<int, string> id)
    {
        uint Four(long at) => at >= 0 && at + 4 <= bytes.Length ? BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan((int)at)) : throw new InvalidDataException("are cut off");
        if (Four(0) != Mark) throw new InvalidDataException("are damaged");
        List<Earned> all = [];
        bool found = false;
        for (uint table = 0, tables = Math.Min(Four(8), 32); table < tables; table++)
        {
            long at = Head + table * Table;
            if (Four(at) != States) continue;
            found = true;
            long length = Four(at + 4) + Entry, count = Four(at + 12), start = (long)Four(at + 16) << 32 | Four(at + 20);
            if (length < Entry + 32 || count > 1000 || start < 0 || start > bytes.Length) throw new InvalidDataException("are damaged");
            for (long i = 0; i < count; i++)
            {
                long one = start + i * length + Entry;
                if (Four(one + 4) != 1) continue;
                all.Add(new(id((int)Math.Min(Four(one), int.MaxValue)), true, Time((ulong)Four(one + 24) << 32 | Four(one + 28), now), null));
            }
        }
        return found ? all : throw new InvalidDataException("are damaged");
    }

    // Millionths of a second since the year 1. There were no trophies before 2008, and a wrong clock gives no time.
    private static DateTimeOffset? Time(ulong value, DateTimeOffset now)
    {
        if (value > (ulong)(DateTime.MaxValue.Ticks / 10)) return null;
        var time = new DateTimeOffset((long)value * 10, TimeSpan.Zero);
        return time.Year >= 2008 && time <= now + TimeSpan.FromDays(1) ? time : null;
    }

    // RPCS3 can be writing it, so nothing is locked. Null when there is no such file.
    private static byte[]? Bytes(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > Largest) throw new InvalidDataException("are too large");
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (EndOfStreamException) { throw new InvalidDataException("are being written"); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    [GeneratedRegex(@"^[A-Z]{4}\d{5}_\d{2}$", RegexOptions.IgnoreCase)] private static partial Regex Number();
}
