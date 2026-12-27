using System.Globalization;
using System.Text.Json;
using Sofaro.Core;

namespace Sofaro.Integrations.Guards;

/// <summary>Whether a game is known to have a program against cheating, by the list of AreWeAntiCheatYet. Made for guards that leave no file in the folder
/// of the game, above all Steam's own (VAC): AntiCheat looks for the files, this one knows the names. Both are asked, and one yes is enough.</summary>
/// <remarks>In doubt it says yes. A no only means that the list does not name the game: a new or a rare one can have a guard all the same.</remarks>
public static class GuardedGames
{
    private sealed record Content(HashSet<uint> Steam, HashSet<string> Names);
    private static readonly Lazy<Content> Known = new(Read);

    // Said behind the name of the same game. The list has the game without them.
    private static readonly HashSet<string> Extras = new(StringComparer.OrdinalIgnoreCase)
    {
        "edition", "standard", "deluxe", "ultimate", "premium", "gold", "complete", "definitive", "digital", "legacy", "enhanced", "multiplayer", "singleplayer", "campaign", "beta", "demo"
    };

    // SteamId is the number of the game at Steam, when it is from there. The title counts as well: a game can have several numbers, and the list knows one.
    public static bool Listed(string? steamId, string title)
    {
        var known = Known.Value;
        if (uint.TryParse(steamId, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && known.Steam.Contains(number)) return true;
        var keys = Spellings(title ?? "").Select(NameKey.Of).Where(key => key.Length > 0).ToArray();
        // Nobody can say which game this is.
        return keys.Length == 0 || keys.Any(known.Names.Contains);
    }

    // As it is, and without what is only said behind it: brackets, " - Multiplayer", "Deluxe Edition".
    private static IEnumerable<string> Spellings(string title)
    {
        yield return title;
        var bare = NameKey.Short(title);
        yield return bare;
        foreach (var dash in new[] { " - ", " – ", " — " })
            if (bare.IndexOf(dash, StringComparison.Ordinal) is > 0 and var at) yield return bare[..at];
        var words = bare.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int left = words.Length;
        while (left > 1 && Extras.Contains(words[left - 1].Trim(':', '-', '–', ','))) left--;
        if (left < words.Length) yield return string.Join(' ', words[..left]);
    }

    private static Content Read()
    {
        using var stream = typeof(GuardedGames).Assembly.GetManifestResourceStream("guarded-games.json")!;
        using var document = JsonDocument.Parse(stream);
        HashSet<uint> steam = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (var game in document.RootElement.GetProperty("games").EnumerateArray())
        {
            var name = game[0].GetString()!;
            // "Modern Warfare (2019)" is called "Modern Warfare" in a library.
            names.UnionWith([NameKey.Of(name), NameKey.Of(NameKey.Short(name))]);
            if (game.GetArrayLength() > 1) steam.Add(game[1].GetUInt32());
        }
        names.Remove("");
        return new(steam, names);
    }
}
