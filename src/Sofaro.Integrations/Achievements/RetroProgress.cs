using System.Globalization;
using System.Text.Json;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Achievements;

// What the player earned in one game of RetroAchievements.
internal sealed class RetroProgress(RetroClient client, ProgressStore store, TimeProvider clock)
{
    private sealed record Answer(Listed[] List, Earned[] Earned);

    internal async Task<KeptProgress?> Get(int game, string player, bool ask, CancellationToken stop, bool played = false)
    {
        var key = $"retro:{game}";
        var old = store.Of(key, player);
        if (!ask || !store.Turn(key, player, old, played)) return old;
        try { return await Load(game, key, old, player, stop).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            store.Again(key, player);
            throw;
        }
    }

    private async Task<KeptProgress?> Load(int game, string key, KeptProgress? old, string player, CancellationToken stop)
    {
        var (result, ulid) = await client.Ulid(stop).ConfigureAwait(false);
        Answer? answer = null;
        if (ulid != null) (result, answer) = await client.Ask("API_GetGameInfoAndUserProgress", $"g={game}&u={ulid}", root => Read(root, game), stop).ConfigureAwait(false);
        if (result == WebResult.Denied) store.Again(key, player);
        // A game does not lose its achievements, so such an answer is not believed.
        if (answer == null || answer.List.Length == 0 && old?.List.Length > 0) return old;
        var now = clock.GetUtcNow();
        var next = new KeptProgress(answer.List.Length > 0 ? OnlineState.Found : OnlineState.None, player, now, now, answer.List, answer.Earned);
        store.Set(key, next);
        return next;
    }

    // An unknown game or player is "[]". So is a game whose achievements are all withdrawn, but only inside of it.
    private static Answer? Read(JsonElement root, int game)
    {
        if (root.Whole("ID") != game || !root.TryGetProperty("Achievements", out var all)) return null;
        JsonElement[] list;
        switch (all.ValueKind)
        {
            case JsonValueKind.Object: list = [.. all.EnumerateObject().Select(one => one.Value)]; break;
            case JsonValueKind.Array: list = [.. all.EnumerateArray()]; break; // PHP writes an empty object this way.
            default: return null;
        }
        var ones = list.Select(one => (Id: one.Whole("ID"), Order: one.Whole("DisplayOrder") ?? 0, One: one)).Where(one => one.Id > 0).DistinctBy(one => one.Id).OrderBy(one => one.Order).ThenBy(one => one.Id).ToArray();
        // With entries and none that can be read it is something else.
        return list.Length > 0 && ones.Length == 0 ? null : new([.. ones.Select(one => Entry($"{one.Id}", one.One))], [.. ones.Select(one => Mine($"{one.Id}", one.One)).OfType<Earned>()]);
    }

    private static Listed Entry(string id, JsonElement one)
    {
        var badge = one.Text("BadgeName") is { Length: > 0 and < 40 } name && name.All(char.IsAsciiLetterOrDigit) ? "https://media.retroachievements.org/Badge/" + name : null;
        return new(id, one.Text("Title")?.Trim() is { Length: > 0 } title ? title : $"Achievement {id}", one.Text("Description")?.Trim() ?? "", false, badge + (badge == null ? null : ".png"), badge + (badge == null ? null : "_lock.png"));
    }

    // Earned the easy way or the hard way (without save states) is earned. Only then the dates are there.
    private static Earned? Mine(string id, JsonElement one)
    {
        string[] dates = [.. new[] { one.Text("DateEarned"), one.Text("DateEarnedHardcore") }.Where(date => !string.IsNullOrWhiteSpace(date)).OfType<string>()];
        if (dates.Length == 0) return null;
        // Their clock is UTC, and the text does not say so.
        var times = dates.Select(date => DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ? time : (DateTimeOffset?)null).OfType<DateTimeOffset>().ToArray();
        return new(id, true, times.Length > 0 ? times.Min() : null, null);
    }
}
