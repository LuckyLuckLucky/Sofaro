using System.Security.Cryptography;
using System.Text;
using Sofaro.Core;

namespace Sofaro.Application;

// The id of a found game follows from the game itself. So a library that is built again, or one that lives only in memory
// for a session, gives it the id under which its play history and its cover are stored.
public static class GameIds
{
    // The best one first. A mark stays when the folder moves, but a copy beside the original has the same one.
    public static string[] Of(string source, string key, string? mark)
    {
        if (source == LibrarySources.File) return [key];
        var place = Hash(source, "key", LibrarySources.HasPaths(source) ? key.ToUpperInvariant() : key);
        return mark == null ? [place] : [Hash(source, "mark", mark), place];
    }

    // The ids a game can have had while its library could not be used. Not those that belong to a game,
    // and not those that fit several.
    public static ILookup<string, string> Others(LibrarySnapshot library)
    {
        var resolve = library.Resolver();
        var games = library.Games.Select(game => game.Id).ToHashSet(StringComparer.Ordinal);
        return library.Installations.SelectMany(i => Of(i.Source, i.SourceKey, i.Mark).Select(id => (Game: resolve(i.GameId), Id: id)))
            .Where(pair => !games.Contains(pair.Id)).Distinct().GroupBy(pair => pair.Id, StringComparer.Ordinal).Where(group => group.Count() == 1)
            .Select(group => group.First()).ToLookup(pair => pair.Game, pair => pair.Id, StringComparer.Ordinal);
    }

    private static string Hash(string source, string kind, string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{source}|{kind}|{value}")).AsSpan(0, 16));
}
