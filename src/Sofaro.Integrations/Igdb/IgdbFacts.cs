using System.Text.Json;
using System.Text.RegularExpressions;
using Sofaro.Core;

namespace Sofaro.Integrations.Igdb;

// What IGDB says about a game. Asked is the question it was found with: when that changes, this is asked anew.
// Main and Everything are minutes. Video is an id of YouTube.
public sealed record IgdbFacts(int Id, string Asked, DateOnly Day, GameText Text, int? Main = null, int? Everything = null, string? Video = null)
{
    // YouTube did not want to play this video here on this day.
    public DateOnly? Refused { get; init; }

    // By which rules it was read. After a change everything is asked again, and not only after a month.
    public int Rule { get; init; }

    // The marks of those who rate games by age, see AgeRating.
    public int[]? Ages { get; init; }
}

// Asks for many games at once and reads the answers.
internal static partial class IgdbReader
{
    internal const int Most = 500, Rule = 3; // 2: gameplay videos count. 3: ratings by age.
    private const int LongestHours = 1000, Port = 11;
    internal const string Credit = "IGDB.com";

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")] private static partial Regex VideoId();
    [GeneratedRegex(@"\b(review|walkthrough|longplay|let'?s play|playthrough|speedrun)\b", RegexOptions.IgnoreCase)] private static partial Regex NoTrailer();

    // At most 500. Null when there is no answer now. What IGDB no longer has is missing in the result.
    internal static async Task<Dictionary<int, JsonElement>?> Games(IgdbClient client, int[] ids, CancellationToken stop) => await client.Ask("games",
        "fields summary, genres.name, release_dates.platform, release_dates.y, release_dates.m, release_dates.d, videos.name, videos.video_id, version_parent, parent_game, game_type, age_ratings.rating_category; " +
        $"where id = ({string.Join(',', ids)}); limit {Most};", stop).ConfigureAwait(false) is { } answer
        ? answer.Where(game => game.Number("id") is > 0 and <= int.MaxValue).DistinctBy(game => game.Number("id")).ToDictionary(game => (int)game.Number("id")!) : null;

    internal static async Task<Dictionary<int, (int? Main, int? Everything)>?> Lengths(IgdbClient client, int[] ids, CancellationToken stop) => await client.Ask("game_time_to_beats",
        $"fields game_id, hastily, normally, completely; where game_id = ({string.Join(',', ids)}); limit {Most};", stop).ConfigureAwait(false) is { } answer
        ? answer.Where(one => one.Number("game_id") is > 0 and <= int.MaxValue).DistinctBy(one => one.Number("game_id"))
            .ToDictionary(one => (int)one.Number("game_id")!, one => Length(one.Number("hastily") ?? one.Number("normally"), one.Number("completely"))) : null;

    // Year and maker of games that are only suggestions. What IGDB does not know has neither.
    internal static async Task<Dictionary<int, (int? Year, string? Maker)>?> Suggested(IgdbClient client, int[] ids, CancellationToken stop) => await client.Ask("games",
        $"fields first_release_date, involved_companies.developer, involved_companies.company.name; where id = ({string.Join(',', ids)}); limit {Most};", stop).ConfigureAwait(false) is { } answer
        ? answer.Where(game => game.Number("id") is > 0 and <= int.MaxValue).DistinctBy(game => game.Number("id")).ToDictionary(game => (int)game.Number("id")!, About) : null;

    internal static (int? Year, string? Maker) About(JsonElement game)
    {
        // Seconds since 1970, and games are older than that. From 1950 to 2100.
        int? year = game.Number("first_release_date") is >= -631_152_000 and < 4_102_444_800 and var at ? DateTimeOffset.FromUnixTimeSeconds(at).Year : null;
        var makers = game.List("involved_companies").Where(one => one.ValueKind == JsonValueKind.Object).Select(one => (Made: one.TryGetProperty("developer", out var made) && made.ValueKind == JsonValueKind.True,
            Name: one.TryGetProperty("company", out var company) ? company.Text("name")?.Trim() : null)).Where(one => !string.IsNullOrEmpty(one.Name));
        return (year, makers.OrderByDescending(one => one.Made).FirstOrDefault().Name);
    }

    // Steam numbers and the games they belong to. One number can have several entries.
    internal static async Task<Dictionary<uint, int>?> Steam(IgdbClient client, uint[] ids, CancellationToken stop)
    {
        if (await client.Ask("external_games", $"fields uid, game; where external_game_source = 1 & uid = ({string.Join(',', ids.Select(id => $"\"{id}\""))}); limit {Most};", stop)
            .ConfigureAwait(false) is not { } answer) return null;
        if (answer.Length < Most) return Certain(answer);
        // A full answer can be cut, and a game that is missing in it would lose its text. So the same in halves.
        if (ids.Length < 2 || await Steam(client, ids[..(ids.Length / 2)], stop).ConfigureAwait(false) is not { } games ||
            await Steam(client, ids[(ids.Length / 2)..], stop).ConfigureAwait(false) is not { } more) return null;
        foreach (var (id, game) in more) games[id] = game;
        return games;
    }

    private static Dictionary<uint, int> Certain(JsonElement[] answer) =>
        answer.Select(one => (Uid: uint.TryParse(one.Text("uid"), out uint uid) ? uid : 0, Game: one.Number("game") ?? 0)).Where(one => one is { Uid: > 0, Game: > 0 and <= int.MaxValue })
            .GroupBy(one => one.Uid).Where(same => same.Select(one => one.Game).Distinct().Count() == 1).ToDictionary(same => same.Key, same => (int)same.First().Game);

    // Whose length counts too: another edition of a game takes as long as the game, and so does a port. A remake does not.
    internal static int? Original(JsonElement game) => (int?)(game.Number("version_parent") ?? (game.Number("game_type") == Port ? game.Number("parent_game") : null));

    // Seconds to minutes. If one of them cannot be true, neither is believed.
    internal static (int? Main, int? Everything) Length(long? main, long? everything)
    {
        static bool Possible(long? seconds) => seconds is null or > 0 and <= LongestHours * 3600L;
        if (!Possible(main) || !Possible(everything) || main > everything) return default;
        return (Minutes(main), Minutes(everything));
        static int? Minutes(long? seconds) => seconds is { } some ? (int)Math.Max(1, some / 60) : null;
    }

    // Consoles: only their dates count. A game can be years older or newer elsewhere.
    internal static IgdbFacts Read(JsonElement game, int[] consoles, string asked, DateOnly day, (int? Main, int? Everything) length)
    {
        var summary = game.Text("summary")?.Trim();
        var genres = string.Join(", ", game.List("genres").Select(genre => genre.Text("name")?.Trim()).Where(name => !string.IsNullOrEmpty(name)).Distinct().Take(3));
        var text = new GameText("english", string.IsNullOrEmpty(summary) ? null : summary, string.IsNullOrEmpty(summary) ? null : Credit, genres.Length == 0 ? null : genres,
            game.List("release_dates").Where(date => date.Number("platform") is { } on && consoles.Contains((int)on)).Select(Date).OfType<string>()
                .MinBy(when => when + "-99", StringComparer.Ordinal)); // The exact day comes before "sometime in that year".
        var videos = game.List("videos").Select(video => (Name: video.Text("name") ?? "", Id: video.Text("video_id") ?? "")).Where(video => VideoId().IsMatch(video.Id) && !NoTrailer().IsMatch(video.Name)).ToArray();
        // Most videos of old games are only called "Gameplay video". That is the second choice, after everything that is a trailer.
        var best = videos.OrderByDescending(video => video.Name.Contains("trailer", StringComparison.OrdinalIgnoreCase)).ThenBy(video => video.Name.Contains("gameplay", StringComparison.OrdinalIgnoreCase)).FirstOrDefault().Id;
        return new((int)game.Number("id")!, asked, day, text, length.Main, length.Everything, best)
            { Rule = Rule, Ages = game.List("age_ratings").Select(one => one.Number("rating_category")).Where(mark => mark is > 0 and < 10_000).Select(mark => (int)mark!.Value).Distinct().Order().ToArray() is { Length: > 0 } ages ? ages : null };
    }

    private static string? Date(JsonElement date)
    {
        if (date.Number("y") is not (>= 1950 and <= 2100 and var year)) return null;
        if (date.Number("m") is not (>= 1 and <= 12 and var month)) return $"{year}";
        return date.Number("d") is >= 1 and var day && day <= DateTime.DaysInMonth((int)year, (int)month) ? $"{year}-{month:00}-{day:00}" : $"{year}-{month:00}";
    }
}
