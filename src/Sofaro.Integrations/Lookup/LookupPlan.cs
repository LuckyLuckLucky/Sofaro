using System.Globalization;
using Sofaro.Core;
using Sofaro.Integrations.Covers;
using Sofaro.Integrations.Local;

namespace Sofaro.Integrations.Lookup;

// Names in the order they are tried, the file name first: the collection is named after the same lists.
public sealed record CoverQuestion(string GameId, string Console, string[] Names)
{
    // The games that were joined into it. Without a cover of its own it shows one of theirs, so it needs none.
    public string[] Joined { get; init; } = [];
}

// Without a SteamId the store is searched for the title. Names: the id only lies in the folder of the game and can be wrong.
// It counts when the store has a game of one of these names under it.
public sealed record FactsQuestion(string GameId, string Title, uint? SteamId, string[]? Names = null)
{
    // The drive of a copy is not connected. An id that lies there cannot be seen now, which says nothing about the game.
    public bool Away { get; init; }

    // As for covers from libretro.
    public string[] Joined { get; init; } = [];
}

// What to ask for. Emulated games get covers from libretro and never anything from Steam, where only remakes and
// other games of the same name were found. PC games get everything from Steam.
public sealed record LookupPlan(CoverQuestion[] Covers, FactsQuestion[] Facts)
{
    // Emulated games for IGDB. More consoles than for the covers, which libretro does not have for the Switch. What the player
    // calls a game comes first: the file name of an arcade game is only a code, and "asteroid" is another game than Asteroids.
    public CoverQuestion[] Old { get; init; } = [];

    // Local names the Steam id that lies in the folder of a copied game, if there is one. Then nothing has to be searched by title.
    public static LookupPlan Of(LibrarySnapshot library, Func<string, string?>? local = null)
    {
        var game = library.Resolver();
        var places = new LibraryPlaces(library);
        var installations = library.Installations.Where(i => !i.Hidden && !places.GaveWay(i) && i.State is InstallState.Ready or InstallState.Partial or InstallState.Offline)
            .ToLookup(i => game(i.GameId), StringComparer.Ordinal);
        var steam = library.Entries.Where(entry => entry.Store == LibrarySources.Steam)
            .Select(entry => (Game: game(entry.GameId), Id: Number(entry.StoreId))).Where(entry => entry.Id != null)
            .ToLookup(entry => entry.Game, entry => entry.Id, StringComparer.Ordinal);
        var joined = library.Aliases.ToLookup(alias => game(alias.OldId), alias => alias.OldId, StringComparer.Ordinal);
        List<CoverQuestion> covers = [], old = [];
        List<FactsQuestion> facts = [];
        foreach (var entry in library.Games)
        {
            if (entry.Hidden || game(entry.Id) != entry.Id) continue;
            var own = installations[entry.Id].OrderBy(i => i.State).ThenBy(i => i.Id, StringComparer.Ordinal).ToArray();
            if (own.Length == 0) continue;
            if (own.FirstOrDefault(i => Igdb.IgdbConsoles.Of(places.Console(i)) != null) is { } listed) old.Add(Question(entry, listed) with { Names = Names([entry.Shown, entry.Title, listed.Title, .. FileNames(listed)]) });
            if (own.FirstOrDefault(i => LibretroConsoles.Of(places.Console(i)) != null) is { } emulated) covers.Add(Question(entry, emulated) is var asked && LibretroConsoles.Of(asked.Console)![0] == "MAME"
                ? asked with { Names = Names([entry.Shown, entry.Title, emulated.Title, .. FileNames(emulated)]) } : asked); // The file name of an arcade game is a code.
            // Only a game that is nothing but a PC game. A port of a console game would find the remake.
            else if (own.All(i => places.Console(i) == GameFolders.Pc) && !string.IsNullOrWhiteSpace(entry.Shown))
            {
                var known = steam[entry.Id].FirstOrDefault();
                var from = known != null ? null : own.Where(i => i.Source is LibrarySources.Local or LibrarySources.Gog or LibrarySources.Epic && i.State != InstallState.Offline)
                    .Select(i => (At: i, Id: local?.Invoke(i.Folder) is { } id ? Number(id) : null)).FirstOrDefault(found => found.Id != null) is { Id: not null } found ? found : ((StoredInstallation At, uint? Id)?)null;
                facts.Add(new(entry.Id, entry.Shown, known ?? from?.Id, from is { } folder ? [entry.Shown, entry.Title, folder.At.Title, Path.GetFileName(folder.At.Folder.TrimEnd('\\', '/'))] : null)
                    { Away = known == null && from == null && own.Any(i => i.Source == LibrarySources.Local && i.State == InstallState.Offline), Joined = [.. joined[entry.Id]] });
            }
        }
        return new([.. covers], [.. facts]) { Old = [.. old] };

        CoverQuestion Question(StoredGame entry, StoredInstallation at)
            => new(entry.Id, places.Console(at)!, Names([.. FileNames(at), at.Title, entry.Title, entry.Shown])) { Joined = [.. joined[entry.Id]] };
        static string[] Names(string?[] all) => [.. all.OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal)];
    }

    private static uint? Number(string id) => uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) && number != 0 ? number : null;

    // The key of an emulated game is the path of its file or folder. A dot can also belong to the name ("Dr. Mario").
    private static IEnumerable<string> FileNames(StoredInstallation installation)
    {
        var name = installation.SourceKey[(installation.SourceKey.LastIndexOfAny(['\\', '/', '|']) + 1)..];
        int dot = name.LastIndexOf('.');
        if (dot > 0 && name.Length - dot is >= 2 and <= 6 && name[(dot + 1)..].All(char.IsAsciiLetterOrDigit)) yield return name[..dot];
        yield return name;
    }
}
