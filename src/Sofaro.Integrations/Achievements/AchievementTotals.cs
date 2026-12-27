using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Achievements;

// Which achievements a game has, with their names and pictures, from the list that Steam shows everybody. Only the app id is sent, no key and
// no account. For games whose files name only what was earned. The answer is kept, so without internet it is still known.
public sealed class AchievementTotals(HttpClient http, TimeProvider clock, string profile)
{
    private const string Pictures = "https://shared.akamai.steamstatic.com/community_assets/images/apps/";

    // List is null when only the names are known: from an older Sofaro, or because Steam gave nothing else.
    private sealed record Kept(DateTimeOffset At, string[] Names, Public[]? List = null, bool Tried = false); // Tried: the list with the pictures was asked for, and Steam gave none.
    // One of the public list. The pictures are names of files.
    private sealed record Public(string Id, string Title, string Text, bool Hidden, string? Icon, string? Gray);

    private readonly WebSource source = new(http, clock, new("Steam achievements", ["api.steampowered.com"], TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1), 1, 4 * 1024 * 1024, NoneIsForbidden: true)); // It says 403 for a game without achievements.
    private readonly string file = Path.Combine(profile, "lookup", "achievements.json");
    private readonly SemaphoreSlim turn = new(1);
    private Dictionary<string, Kept>? kept;

    // The same result when nothing better is known. It never throws for the network or the disk.
    public async Task<GameAchievements?> Complete(GameAchievements? found, bool ask, CancellationToken stop) => (await Count(found, ask, stop).ConfigureAwait(false)).All;

    // The same with the address of each picture, by the id of its achievement.
    public async Task<CountedAchievements> Count(GameAchievements? found, bool ask, CancellationToken stop)
    {
        const string steam = "steam:";
        if (found is not { WholeList: false, Progress: ProgressState.Read } || !found.Key.StartsWith(steam, StringComparison.Ordinal) ||
            found.Key[steam.Length..] is not { Length: > 0 } id || !id.All(char.IsAsciiDigit)) return new(found);
        await turn.WaitAsync(stop).ConfigureAwait(false);
        Public[] list;
        try { list = await List(id, ask, stop).ConfigureAwait(false); }
        finally { turn.Release(); }
        if (list.Length == 0) return new(found);
        var all = With(found, list);
        var done = all.List.Where(one => one.Unlocked).Select(one => one.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> pictures = new(StringComparer.OrdinalIgnoreCase);
        foreach (var one in list)
            if ((done.Contains(one.Id) ? one.Icon : one.Gray ?? one.Icon) is { } picture) pictures[one.Id] = $"{Pictures}{id}/{picture}";
        return new(all, pictures);
    }

    private static Public[] Plain(string[] names) => [.. names.Select(name => new Public(name, "", "", false, null, null))];

    private async Task<Public[]> List(string id, bool ask, CancellationToken stop)
    {
        kept ??= CacheFile.Read<Dictionary<string, Kept>>(file) ?? [];
        var old = kept.GetValueOrDefault(id) is { Names: not null } known ? known : null;
        var age = clock.GetUtcNow() - old?.At;
        Public[] Old() => old?.List ?? Plain(old?.Names ?? []);
        // A game can get new ones later. One without any is asked again sooner, in case the answer was wrong. Where only the names are known it is
        // worth a question every day. An older Sofaro knew nothing of the pictures, so what it has kept is asked for again at once.
        if (!ask || age >= TimeSpan.Zero && age < TimeSpan.FromDays(old!.Names.Length == 0 ? 7 : old.List != null ? 30 : old.Tried ? 1 : 0)) return Old();
        var said = await source.Get(new($"https://api.steampowered.com/IPlayerService/GetGameAchievements/v1/?appid={id}&language=english&format=json"), stop).ConfigureAwait(false);
        if (said.Result == WebResult.Later) return Old();
        if (said.Result == WebResult.Found && Listed(said.Body) is { Length: > 0 } list)
        {
            source.Works();
            return Keep(id, [.. list.Select(one => one.Id)], list);
        }
        // The older list knows only the names, and it says clearly when there are none.
        var answer = await source.Get(new($"https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v2/?gameid={id}&format=json"), stop).ConfigureAwait(false);
        if (answer.Result == WebResult.Later) return Old();
        string[] names = [];
        if (answer.Result == WebResult.Found)
        {
            try { names = Parse(answer.Body); }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                source.Fail("sent something unreadable");
                return Old();
            }
            source.Works();
        }
        // A game does not lose its achievements, so an empty answer only moves the next question.
        if (old != null && (names.Length == 0 || old.List != null)) return Keep(id, old.Names, old.List);
        return Keep(id, names, null);
    }

    private Public[] Keep(string id, string[] names, Public[]? list)
    {
        kept![id] = new(clock.GetUtcNow(), names, list, Tried: true);
        try { CacheFile.Write(file, kept); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Asked again next time.
        return list ?? Plain(names);
    }

    // {"response":{"achievements":[{"internal_name":"…","localized_name":"…","localized_desc":"…","icon":"….jpg","icon_gray":"….jpg","hidden":false}]}}
    // Null when it cannot be used. Then the older list is asked.
    private static Public[]? Listed(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return !document.RootElement.TryGetProperty("response", out var all) || !all.TryGetProperty("achievements", out var list) ? null
                : [.. list.EnumerateArray().Where(one => !(one.TryGetProperty("archived", out var gone) && gone.ValueKind == JsonValueKind.True))
                    .Select(one => new Public(Text(one, "internal_name") ?? "", Text(one, "localized_name") ?? "", Text(one, "localized_desc") ?? "",
                        one.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True, Picture(one, "icon"), Picture(one, "icon_gray")))
                    .Where(one => one.Id.Length > 0).DistinctBy(one => one.Id, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }

        static string? Text(JsonElement one, string name) => one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()?.Trim() is { Length: > 0 } text ? text : null;
        // Only a plain name of a file: it becomes a part of an address.
        static string? Picture(JsonElement one, string name) => Text(one, name) is { } file && file.All(c => char.IsAsciiLetterOrDigit(c) || c == '.') ? file : null;
    }

    private static string[] Parse(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        return !document.RootElement.TryGetProperty("achievementpercentages", out var all) || !all.TryGetProperty("achievements", out var list) ? []
            : [.. list.EnumerateArray().Select(one => one.GetProperty("name").GetString()).OfType<string>().Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    // One that was earned and is not in the list is kept, so nothing earned disappears. One that is locked and not in it no longer exists.
    private static GameAchievements With(GameAchievements found, Public[] list)
    {
        var mine = found.List.ToDictionary(one => one.Id, StringComparer.OrdinalIgnoreCase);
        List<Achievement> all = [.. list.Select(one => Named(mine.Remove(one.Id, out var own) ? own : new Achievement(one.Id, ProgressFile.Readable(one.Id)), one))];
        all.AddRange(mine.Values.Where(one => one.Unlocked));
        return found with { List = [.. all], WholeList = true };

        // The files name only the ids. Steam knows what they are called in the game.
        static Achievement Named(Achievement own, Public one) => own with
        {
            Title = one.Title.Length > 0 ? one.Title : own.Title, Description = own.Description.Length > 0 ? own.Description : one.Text, Hidden = own.Hidden || one.Hidden
        };
    }
}

// Pictures: where that of each achievement can be loaded, by its id. Empty when nobody knows.
public sealed record CountedAchievements(GameAchievements? All, IReadOnlyDictionary<string, string>? Pictures = null);
