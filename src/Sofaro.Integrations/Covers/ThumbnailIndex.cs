using Sofaro.Core;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Covers;

// The names of all boxarts of one collection. With them a game is found without asking the server name by name,
// and "is not there" is known for sure. Partial: the list was too long to be complete.
internal sealed partial class ThumbnailIndex
{
    internal sealed record Entry(string Name, bool Link);

    private readonly Dictionary<string, Entry> exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Entry>> titles = new(StringComparer.Ordinal);
    private readonly Entry[] entries;

    internal bool Partial { get; }
    internal DateTimeOffset Fetched { get; }

    internal ThumbnailIndex(IEnumerable<Entry> names, bool partial, DateTimeOffset fetched)
    {
        entries = [.. names];
        Partial = partial;
        Fetched = fetched;
        foreach (var entry in entries)
        {
            exact.TryAdd(entry.Name, entry);
            foreach (var key in Keys(entry.Name))
            {
                if (!titles.TryGetValue(key, out var same)) titles[key] = same = [];
                same.Add(entry);
            }
        }
    }

    // libretro replaces these characters in its file names.
    internal static string Safe(string name) => Replaced().Replace(name, "_");

    // "GG Shinobi, The ~ Shinobi" has two titles.
    internal static IEnumerable<string> Keys(string name) =>
        NameKey.Short(name).Split(" ~ ").Select(NameKey.Of).Where(key => key.Length > 0).Distinct();

    // The best pictures first. The names are tried in their order; a later one counts only if the earlier ones found nothing.
    // Regions is the wish of the player for names that say nothing about it.
    internal Entry[] Find(IEnumerable<string> names, string[] regions)
    {
        foreach (var name in names)
        {
            var found = Keys(name).SelectMany(key => titles.GetValueOrDefault(key) ?? []).Distinct();
            var tags = Tags(name);
            var wanted = tags.Where(IsRegion).ToArray() is { Length: > 0 } own ? [.. own, .. regions] : regions;
            var ranked = found.Select(entry => (Entry: entry, Tags: Tags(entry.Name)))
                // An early or changed version often has no real cover, unless the file is that version.
                .OrderBy(f => f.Tags.Except(tags).Concat(tags.Except(f.Tags)).Count(IsUnusual))
                .ThenBy(f => f.Tags.Select(tag => Array.IndexOf(wanted, tag)).Where(at => at >= 0).DefaultIfEmpty(wanted.Length).Min())
                .ThenByDescending(f => f.Tags.Count(tags.Contains))
                .ThenBy(f => f.Entry.Link)
                .ThenBy(f => f.Tags.Length)
                .ThenBy(f => f.Entry.Name, StringComparer.Ordinal)
                .Select(f => f.Entry);
            if (exact.TryGetValue(Safe(name), out var same)) ranked = ranked.Where(entry => entry != same).Prepend(same);
            if (ranked.ToArray() is { Length: > 0 } result) return result;
        }
        return [];
    }

    // "(USA, Europe) (Rev 1)" are three: usa, europe, rev 1.
    private static string[] Tags(string name) =>
        [.. Bracket().Matches(name).SelectMany(match => match.Groups[1].Value.Split(',')).Select(tag => tag.Trim().ToLowerInvariant())
            .Select(tag => tag switch { "us" => "usa", "euro" or "eu" => "europe", _ => tag }).Where(tag => tag.Length > 0).Distinct()];

    private static bool IsRegion(string tag) => tag is "usa" or "europe" or "world" or "japan" or "germany" or "france" or "spain" or "italy" or
        "uk" or "australia" or "korea" or "brazil" or "china" or "taiwan" or "asia" or "netherlands" or "sweden" or "canada" or "scandinavia" or
        "portugal" or "denmark" or "norway" or "finland" or "poland" or "russia" or "greece" or "hong kong" or "latin america";

    private static bool IsUnusual(string tag) => Unusual().IsMatch(tag);

    // What the player most likely had on the shelf. Unknown countries get the versions most games exist in.
    internal static string[] RegionsOf(string country)
    {
        country = country.ToUpperInvariant();
        return country switch
        {
            "DE" or "AT" or "CH" => ["germany", .. Europe],
            "FR" => ["france", .. Europe],
            "ES" => ["spain", .. Europe],
            "IT" => ["italy", .. Europe],
            "GB" or "IE" => ["uk", .. Europe],
            "NL" or "BE" or "LU" or "PT" or "SE" or "NO" or "DK" or "FI" or "PL" or "CZ" or "SK" or "HU" or "GR" or "RO" or "BG" or "HR" or "SI" or
                "EE" or "LV" or "LT" or "UA" or "TR" => Europe,
            "AU" or "NZ" => ["australia", .. Europe],
            "JP" => ["japan", "world", "asia", "usa", "europe"],
            "KR" => ["korea", "world", "asia", "usa", "japan", "europe"],
            "BR" => ["brazil", "usa", "world", "europe", "japan"],
            _ => ["usa", "world", "europe", "japan"]
        };
    }
    private static readonly string[] Europe = ["europe", "world", "usa", "japan"];

    // The answer of GitHub for one folder: {"tree":[{"path":"Tetris (World).png","mode":"100644",...}],"truncated":false}
    // Mode 120000 is a link: its content is the name of another picture.
    internal static ThumbnailIndex? FromGitHub(byte[] answer, DateTimeOffset now)
    {
        try
        {
            using var json = JsonDocument.Parse(answer);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("tree", out var tree) ||
                tree.ValueKind != JsonValueKind.Array) return null;
            List<Entry> names = [];
            foreach (var item in tree.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String &&
                    path.GetString() is { } name && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && IsPlain(name))
                    names.Add(new(name[..^4], item.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String && mode.GetString() == "120000"));
            return new(names, json.RootElement.TryGetProperty("truncated", out var cut) && cut.ValueKind == JsonValueKind.True, now);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }

    // The answer for the repository itself. Null when it makes no sense or is not complete.
    internal static bool? HasFolder(byte[] answer, string folder)
    {
        try
        {
            using var json = JsonDocument.Parse(answer);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("tree", out var tree) || tree.ValueKind != JsonValueKind.Array) return null;
            if (tree.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String && path.GetString() == folder)) return true;
            return json.RootElement.TryGetProperty("truncated", out var cut) && cut.ValueKind == JsonValueKind.True ? null : false;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }

    internal static bool IsPlain(string name) => name.Length is > 4 and < 300 && name.IndexOfAny(['/', '\\', '\n', '\r', '\0', '*']) < 0;

    // Our own copy: a first line with version, date and completeness, then one name per line, links with a star.
    internal byte[] ToFile() => Encoding.UTF8.GetBytes(string.Join('\n',
        entries.Select(entry => (entry.Link ? "*" : "") + entry.Name).Prepend($"1|{Fetched.ToString("o", CultureInfo.InvariantCulture)}|{(Partial ? "partial" : "whole")}|{entries.Length}")));

    internal static ThumbnailIndex? FromFile(string path)
    {
        try
        {
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0 || lines[0].Split('|') is not ["1", var date, var state, var count] || count != (lines.Length - 1).ToString(CultureInfo.InvariantCulture) ||
                !DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var fetched)) return null;
            return new(lines.Skip(1).Select(line => line.StartsWith('*') ? new Entry(line[1..], true) : new(line, false)), state != "whole", fetched);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // Double quotes cannot be in a file name on Windows, but in a title.
    [GeneratedRegex(@"[&*/:`<>?\\|""]")] private static partial Regex Replaced();
    [GeneratedRegex(@"[\(\[]([^\)\]]*)[\)\]]")] private static partial Regex Bracket();
    [GeneratedRegex(@"^(beta|proto|prototype|demo|sample|kiosk|debug|promo|pirate|unl|hack|aftermarket|homebrew|bootleg.*|playchoice-10|possible proto|test program|virtual console|.*virtual console|gamecube|.*collection|program|bios)( \d+)?$")]
    private static partial Regex Unusual();
}
