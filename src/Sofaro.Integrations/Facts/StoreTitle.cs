using Sofaro.Core;
using System.Text.RegularExpressions;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Facts;

// Finds a local game among the results of a store search. A wrong game is worse than none, so every step must
// lead to exactly one, and numbers always have to match.
internal static partial class StoreTitle
{
    internal sealed record Hit(uint Id, string Name);

    internal static Hit? Choose(string title, IReadOnlyList<Hit> hits)
    {
        title = NameKey.Short(title);
        var key = NameKey.Of(title);
        if (key.Length == 0) return null;
        // 1. The same name.
        var same = hits.Where(hit => NameKey.Of(hit.Name) == key).DistinctBy(hit => hit.Id).ToArray();
        if (same.Length > 0) return Only(same);
        var games = hits.Where(hit => !Extra().IsMatch(hit.Name)).DistinctBy(hit => hit.Id).ToArray();
        // 2. The same game in another package. "Remastered" or "Definitive" are games of their own and do not count.
        var plain = Package(title);
        same = [.. games.Where(hit => Package(hit.Name) == plain)];
        if (same.Length > 0) return Only(same);
        // 3. The store adds a subtitle: "TOEM" is "TOEM: A Photo Adventure". One short word fits too many games.
        if (key.Length < 4) return null;
        return Only([.. games.Where(hit => Subtitle().Match(hit.Name) is { Success: true } match &&
            NameKey.Of(hit.Name[..match.Index]) == key && !match.Value.Any(char.IsDigit) && !Another().IsMatch(match.Value))]);
    }

    // Folders are sometimes cut off before the last word. Only for an id that lies in the folder: a search by such a name would guess.
    internal static bool Completes(string title, string store)
    {
        if (title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3) return false;
        string ours = NameKey.Of(title), theirs = NameKey.Of(store), last = NameKey.Of(store.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "");
        // A number, a remake or something sold beside the game is no missing word.
        return ours.Length > 0 && theirs == ours + last && last.Length > 0 && last.All(char.IsLetter) && Package(store) == theirs &&
            !Extra().IsMatch(last) && !Another().IsMatch(last);
    }

    // The title as the store writes it. Null when it is another name.
    internal static string? Spelling(string title, GameFacts facts)
    {
        var name = string.Join(' ', Marks().Replace(PlainText.Clean(facts.Name)!, "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        // Without a title in the facts the id was certain.
        if (name.Length == 0 || NameKey.Of(title) is var key && (key.Length == 0 || key != NameKey.Of(name)) && !(facts.Title == null && Completes(title, name))) return null;
        // Some stores write everything in capitals. That is loud, not right.
        return name == title || name == name.ToUpperInvariant() && title != title.ToUpperInvariant() ? null : name;
    }

    private static Hit? Only(Hit[] hits) => hits.Length == 1 ? hits[0] : null;

    private static string Package(string title) => NameKey.Of(Edition().Replace(title, ""));

    // What is sold beside a game. A game that is really called so has the same name and was found before.
    [GeneratedRegex(@"\b(soundtracks?|ost|dlc|packs?|demo|donation|artbook|art book|season pass|expansion|bundle|upgrade|playtest|server|editor|sdk|wallpapers?|trailer|beta|test)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Extra();
    [GeneratedRegex(@"[\s:\-–—]*\b(goty|game of the year|complete|deluxe|digital deluxe|gold|ultimate|standard|digital|premium)( edition)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Edition();
    [GeneratedRegex("[™®©]")] private static partial Regex Marks();
    [GeneratedRegex(@"(:|\s[-–—])\s+\S.*$")] private static partial Regex Subtitle();
    [GeneratedRegex(@"\b(remaster(ed)?|remake|definitive|anniversary|redux|enhanced|director['’]?s cut|classic|vr|online|chapter|episode|part|ii|iii|iv|vi|vii|viii|ix)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Another();
}
