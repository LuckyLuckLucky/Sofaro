using System.Text.RegularExpressions;

namespace Sofaro.Integrations.Emulation;

// Titles from the names of game files: "Legend of Zelda, The - Majora's Mask 3D (Europe) (En,Fr)" is "The Legend of Zelda - Majora's Mask 3D".
internal static partial class EmulatedTitle
{
    // Raw is the name with all its tags, Subfolder where the file lies below the folder of the console.
    internal sealed record Named(string Title, string Raw, string Subfolder, string File);

    internal static string Clean(string raw, bool arcade = false)
    {
        var name = raw.Contains(' ') ? raw : raw.Replace('_', ' ');
        // The databases of libretro write "_" where a file name allows no other character, nearly always for "&".
        name = Tag().Replace(name, " ").Replace(" _ ", " & ");
        // Two names of one game. The first one is enough for the shelf.
        name = First(name, " ~ ");
        if (arcade) name = Version().Replace(First(name, " / ").TrimEnd(), "");
        name = Spaces().Replace(name, " ").Trim().TrimEnd('-').TrimEnd();
        if (Article().Match(name) is { Success: true } found) name = $"{found.Groups[2].Value} {found.Groups[1].Value}{found.Groups[3].Value}";
        name = Shouted().Replace(name, words => SmallWord().IsMatch(words.Value) ? Quiet(words.Value) : words.Value);
        return name.Length == 0 ? raw : name;
    }

    // Games of one console with the same title get what tells them apart: "Tetris (Japan)" and "Tetris (Rev 1)".
    internal static string[] Apart(IReadOnlyList<Named> games)
    {
        var titles = games.Select(game => game.Title).ToArray();
        foreach (var twins in Enumerable.Range(0, games.Count).GroupBy(i => games[i].Title, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
        {
            var tags = twins.ToDictionary(i => i, i => Tags(games[i].Raw));
            var shared = tags.Values.Aggregate((a, b) => [.. a.Intersect(b, StringComparer.OrdinalIgnoreCase)]);
            var own = tags.ToDictionary(pair => pair.Key, pair => pair.Value.Except(shared, StringComparer.OrdinalIgnoreCase).ToLookup(Languages().IsMatch));
            var label = own.ToDictionary(pair => pair.Key, pair => string.Join(", ", pair.Value[false]));
            // A list of languages is long, so it is shown only when the region says nothing.
            foreach (var i in Alike(label)) label[i] = Joined(label[i], string.Join(", ", own[i][true]));
            // "Famicom", "Hacks": a folder the player made says more than the name of a file.
            foreach (var i in Alike(label)) label[i] = Joined(label[i], games[i].Subfolder.Replace(Path.DirectorySeparatorChar, ' '));
            bool sameName = twins.Select(i => Path.GetFileNameWithoutExtension(games[i].File)).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
            foreach (var i in Alike(label)) label[i] = Joined(label[i], sameName ? Path.GetExtension(games[i].File).TrimStart('.') : games[i].File);
            foreach (var (i, text) in label) if (text.Length > 0) titles[i] = $"{games[i].Title} ({text})";
        }
        return titles;

        static int[] Alike(Dictionary<int, string> label) =>
            [.. label.GroupBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).SelectMany(group => group).Select(pair => pair.Key)];
        static string Joined(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : $"{a}, {b}";
    }

    private static string[] Tags(string raw) => [.. Tag().Matches(raw).Select(tag => tag.Value.Trim().Trim('(', ')', '[', ']').Trim())
        .Where(tag => tag.Length > 0 && !Noise().IsMatch(tag)).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static string First(string name, string between) => name.IndexOf(between, StringComparison.Ordinal) is > 0 and var at ? name[..at] : name;

    // "THE LEGEND OF ZELDA The Wind Waker HD". Only with a small word in it, "SNK NEO GEO" can be meant that way.
    private static string Quiet(string words) => string.Join(' ', words.Split(' ').Select((word, i) =>
        i > 0 && word is "OF" or "AND" or "IN" ? word.ToLowerInvariant() : word[..1] + word[1..].ToLowerInvariant()));

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]")] private static partial Regex Tag();
    [GeneratedRegex(@"^[A-Z][a-z](-[A-Z]+)?([,_+] ?[A-Z][a-z](-[A-Z]+)?)*$")] private static partial Regex Languages();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^(.+?), (The|A|An|Der|Die|Das|Le|La|Les|El|Los|Las|Il)( -.*|:.*)?$")] private static partial Regex Article();
    [GeneratedRegex(@"\s+(v\.?\s*\d[\d.]*[a-z]?|ver\.?\s*[\d.]*[a-z\d])$", RegexOptions.IgnoreCase)] private static partial Regex Version();
    [GeneratedRegex(@"\b\p{Lu}{2,}( \p{Lu}{2,}){2,}\b")] private static partial Regex Shouted();
    [GeneratedRegex(@"\b(THE|OF|AND)\b")] private static partial Regex SmallWord();
    // Title ids, internal versions, checked dumps and the names of web pages say nothing about the game.
    [GeneratedRegex(@"^(!|(?-i:[a-z]\d?)|[0-9a-f]{16}|v\d+|nsw2u.*|[\w-]+\.(com|net|org|in|to|me|io))$", RegexOptions.IgnoreCase)] private static partial Regex Noise();
}
