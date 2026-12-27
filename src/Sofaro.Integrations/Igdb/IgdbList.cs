using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Facts;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Igdb;

// One game in the list of a console. Kind is a number of IGDB, 5 is a mod and 11 a port.
internal sealed record IgdbGame(int Id, string Name, string[] Others, int? VersionOf, int? Parent, int Kind);

// What was found for a game: one for sure, or some to ask the player about. Several: they have the very same name.
internal sealed record IgdbAnswer(IgdbGame? Hit, IgdbGame[] Near, bool Several = false);

// Finds a game of the player in the list of its console. A wrong game is worse than none.
internal sealed class IgdbList(IgdbGame[] games, DateTimeOffset asked = default)
{
    // When it was loaded. As long as that is the same, the same games are found in it.
    internal DateTimeOffset Asked => asked;

    private readonly ILookup<string, IgdbGame> names = games.ToLookup(game => NameKey.Of(NameKey.Short(game.Name)), StringComparer.Ordinal),
        others = games.SelectMany(game => game.Others.Select(NameKey.Of).Where(key => key.Length >= 4).Distinct().Select(key => (key, game))).ToLookup(pair => pair.key, pair => pair.game, StringComparer.Ordinal);
    // Only those that begin like the title are looked at for a subtitle.
    private readonly ILookup<string, IgdbGame> starts = games.ToLookup(game => Start(NameKey.Of(game.Name)), StringComparer.Ordinal);

    private const int MostNear = 3;
    private readonly Lazy<(IgdbGame Game, NearName[] Names)[]> near = new(() => [.. games.Where(IsGame).Select(game => (game, game.Others.Prepend(game.Name).Select(name => new NearName(name)).ToArray()))]);

    // With the ones that come near when nothing is sure. That takes some milliseconds for each game, so only on a worker.
    internal IgdbAnswer Look(IReadOnlyList<string> titles)
    {
        if (Find(titles) is { } hit) return new(hit, []);
        foreach (var list in new[] { names, others })
            foreach (var key in titles.Where(title => !string.IsNullOrWhiteSpace(title)).Select(title => NameKey.Of(NameKey.Short(title))).Distinct(StringComparer.Ordinal))
                if (key.Length > 0 && list.Contains(key)) return new(null, Offered([.. list[key].DistinctBy(game => game.Id)]), true);
        // The first name is the one the player gave or sees. The others are only another spelling of it.
        if (titles.FirstOrDefault(title => !string.IsNullOrWhiteSpace(title)) is not { } own) return new(null, []);
        var name = new NearName(own);
        return new(null, [.. near.Value.Select(one => (one.Game, Score: one.Names.Max(name.To))).Where(one => one.Score >= NearName.Least)
            .OrderByDescending(one => one.Score).ThenBy(one => one.Game.Name, StringComparer.Ordinal).Take(MostNear).Select(one => one.Game)]);
    }

    private static string Start(string key) => key.Length < 4 ? key : key[..4];

    internal IgdbGame? Find(IEnumerable<string> titles)
    {
        string[] own = [.. titles.Where(title => !string.IsNullOrWhiteSpace(title)).Select(NameKey.Short).Distinct(StringComparer.Ordinal)], keys = [.. own.Select(NameKey.Of).Where(key => key.Length > 0).Distinct(StringComparer.Ordinal)];
        foreach (var list in new[] { names, others })
            foreach (var key in keys)
                if (list.Contains(key)) return Only([.. list[key].DistinctBy(game => game.Id)]);
        foreach (var title in own)
        {
            var near = starts[Start(NameKey.Of(title))].Where(IsGame).ToArray();
            if (StoreTitle.Choose(title, [.. near.Select(game => new StoreTitle.Hit((uint)game.Id, game.Name))]) is { } hit) return near.First(game => game.Id == hit.Id);
        }
        return null;
    }

    // Another edition of a game, or something that is sold beside it, does not make it two games. Neither does its port or its
    // extended version, when the game itself is there too. A remake is a game of its own.
    private static IgdbGame? Only(IgdbGame[] same) => same.Length == 1 ? same[0] : same.Where(game => Own(game, same)).ToArray() is [var one] ? one : null;
    private static bool Own(IgdbGame game, IgdbGame[] same) => game.VersionOf == null && IsGame(game) && !(game.Kind is 10 or 11 && same.Any(other => other.Id == game.Parent));

    // All of them, because no other name leads to one that is left out. The real games stand first.
    private static IgdbGame[] Offered(IgdbGame[] same) => [.. same.OrderBy(game => Own(game, same) ? 0 : IsGame(game) ? 1 : 2)];
    private static bool IsGame(IgdbGame game) => game.Kind is not (1 or 5 or 7 or 12 or 13 or 14);
}

// The lists of all consoles that have games here, on the disk for a month. With them a new game is found without internet.
internal sealed class IgdbLists(IgdbClient client, TimeProvider clock, string cache)
{
    private const int Version = 1, Page = 500, MostPages = 200;
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(30);
    private sealed record Content(int Version, DateTimeOffset Asked, IgdbGame[] Games);
    // Lists that could not be written. Until Sofaro ends they are used from here. The player can ask while the search runs.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Content> unsaved = [];

    // Null when there is none and it cannot be loaded now. An old one is better than nothing.
    // Without load nobody is asked, and one of any age is good enough.
    internal async Task<IgdbList?> Get(int[] consoles, CancellationToken stop, bool load = true)
    {
        var path = Path.Combine(cache, "igdb", string.Join('-', consoles) + ".json");
        var known = unsaved.GetValueOrDefault(path) ?? (CacheFile.Read<Content>(path) is { Version: Version, Games: not null } read && read.Games.All(game => game is { Name: not null, Others: not null }) ? read : null);
        if (!load) return known == null ? null : new(known.Games, known.Asked);
        var age = clock.GetUtcNow() - known?.Asked;
        if (known != null && age >= TimeSpan.Zero && age < Fresh) return new(known.Games, known.Asked);
        if (await Load(consoles, stop).ConfigureAwait(false) is not { } games) return known == null ? null : new(known.Games, known.Asked);
        // Every console has games. A list that lost most of them is a mistake, and its games would lose their texts.
        if (games.Length == 0 || games.Length < known?.Games.Length / 2) return known == null ? null : new(known.Games, known.Asked);
        var now = new Content(Version, clock.GetUtcNow(), games);
        unsaved.TryRemove(path, out _);
        try { CacheFile.Write(path, now); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { unsaved[path] = now; }
        return new(games, now.Asked);
    }

    private async Task<IgdbGame[]?> Load(int[] consoles, CancellationToken stop)
    {
        List<IgdbGame> all = [];
        int last = 0;
        for (int i = 0; i < MostPages; i++)
        {
            var part = await client.Ask("games", "fields name, alternative_names.name, alternative_names.comment, game_localizations.name, version_parent, parent_game, game_type; " +
                $"where platforms = ({string.Join(',', consoles)}) & id > {last}; sort id asc; limit {Page};", stop).ConfigureAwait(false);
            if (part == null) return null;
            foreach (var one in part)
            {
                if (one.Number("id") is not (> 0 and <= int.MaxValue and var id) || one.Text("name") is not { Length: > 0 } name) continue;
                last = Math.Max(last, (int)id);
                all.Add(new((int)id, name, [.. one.List("alternative_names").Where(other => other.Text("comment")?.Contains("acronym", StringComparison.OrdinalIgnoreCase) != true)
                    .Concat(one.List("game_localizations")).Select(other => other.Text("name")).OfType<string>().Where(other => other != name).Distinct(StringComparer.Ordinal)],
                    (int?)one.Number("version_parent"), (int?)one.Number("parent_game"), (int)(one.Number("game_type") ?? 0)));
            }
            if (part.Length < Page) return [.. all];
        }
        return null;
    }
}

internal static class IgdbJson
{
    internal static string? Text(this JsonElement from, string name) => from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    internal static long? Number(this JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;
    internal static IEnumerable<JsonElement> List(this JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}
