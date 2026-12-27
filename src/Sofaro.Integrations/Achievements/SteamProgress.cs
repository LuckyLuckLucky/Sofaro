using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Achievements;

// What the player earned in one game of Steam, with a key of the player. Steam accepts the key in a header, so unlike with most
// programs it never stands in an address (partner.steamgames.com/doc/webapi_overview/auth). The number of the player does.
internal sealed class SteamProgress(HttpClient http, ProgressStore store, TimeProvider clock, ISecretStore secrets)
{
    private const string Name = "Steam", Service = "https://api.steampowered.com/ISteamUserStats/";
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(30);
    // 400: the game has none. 403: the profile is private, or the key is wrong. Only the text says which.
    private readonly WebSource source = new(http, clock, new(Name, ["api.steampowered.com"], TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(1), 1, 8 * 1024 * 1024) { Explains = [400, 403] });
    private string? refused, nobody;

    private sealed record Mine(string Id, bool Unlocked, DateTimeOffset? At, string? Title, string? Description);
    private sealed record Answer(OnlineState State, Mine[] List);

    private string? Key => secrets.Read(SecretNames.SteamApiKey)?.Trim() is { Length: > 0 } value ? value : null;
    private string? User => secrets.Read(SecretNames.SteamId64)?.Trim() is { Length: > 0 } value ? value : null;
    internal bool HasKey => Key != null && User != null;
    internal string? Player => User is { } user ? KeyedAnswer.Player("steam", user) : null;
    internal string? Problem => refused != null && refused == Key ? $"{Name}: the key was not accepted" : nobody != null && nobody == User ? $"{Name}: there is no player with this number" : source.Problem;

    internal async Task<KeptProgress?> Get(string app, string player, string language, bool ask, CancellationToken stop, bool played = false)
    {
        var key = $"steam:{app}";
        var old = store.Of(key, player);
        if (!ask || !store.Turn(key, player, old, played)) return old;
        try { return await Load(app, key, old, player, language, stop).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            store.Again(key, player);
            throw;
        }
    }

    private async Task<KeptProgress?> Load(string app, string key, KeptProgress? old, string player, string language, CancellationToken stop)
    {
        if (User is not { } user || Key is not { } secret || !Accepted(user, secret))
        {
            store.Again(key, player);
            return old;
        }
        var tongue = Uri.EscapeDataString(language);
        // With a language the texts come too. Hidden ones have none in the list.
        var answer = await Ask(secret, $"GetPlayerAchievements/v1/?appid={app}&steamid={user}&l={tongue}", Progress, stop).ConfigureAwait(false);
        if (answer == null)
        {
            if (refused == secret || nobody == user) store.Again(key, player);
            return old;
        }
        var now = clock.GetUtcNow();
        // A game does not lose its achievements, so such an answer is not believed.
        if (answer.State == OnlineState.None && old?.List.Length > 0) return old;
        var (list, listed) = (old?.List ?? [], old?.ListAsked);
        if (answer.State != OnlineState.None && (list.Length == 0 || old!.Language != language || !KeyedAnswer.Within(listed, now, Fresh) || answer.List.Any(mine => list.All(one => !Same(one.Id, mine.Id)))) &&
            await Ask(secret, $"GetSchemaForGame/v2/?appid={app}&l={tongue}", Schema, stop).ConfigureAwait(false) is { Length: > 0 } fresh) (list, listed) = (fresh, now);
        // Without the list the game still says what there is, only without pictures.
        if (list.Length == 0) list = [.. answer.List.Select(mine => new Listed(mine.Id, mine.Title ?? ProgressFile.Readable(mine.Id), "", false, null, null))];
        var texts = answer.List.Where(mine => mine.Description != null).ToDictionary(mine => mine.Id, mine => mine.Description!, StringComparer.OrdinalIgnoreCase);
        list = [.. list.Select(one => one.Description.Length == 0 && texts.TryGetValue(one.Id, out var text) ? one with { Description = text } : one)];
        // Private: what was earned before is still true.
        var next = answer.State == OnlineState.Private ? new KeptProgress(OnlineState.Private, player, now, old?.Seen, list, old?.Earned ?? [])
            : new(answer.State, player, now, now, list, [.. answer.List.Where(mine => mine.Unlocked).Select(mine => new Earned(mine.Id, true, mine.At, null))]);
        next = next with { ListAsked = listed, Language = language };
        store.Set(key, next);
        return next;
    }

    // For the page of the keys. Any answer about any game shows that the key is right, also "this profile is private".
    internal async Task<KeyState> Check(CancellationToken stop)
    {
        if (User is not { } user || Key is not { } secret) return KeyState.Half;
        bool fits = Accepted(user, secret);
        if (refused == secret) return KeyState.Refused;
        if (!fits) return KeyState.Unknown;
        var said = await Ask(secret, $"GetPlayerAchievements/v1/?appid=440&steamid={user}", root => Progress(root) ?? (nobody == null && root.ValueKind == JsonValueKind.Object ? new(OnlineState.None, []) : null), stop).ConfigureAwait(false);
        return said != null ? KeyState.Works : refused == secret ? KeyState.Refused : nobody == user ? KeyState.Unknown : KeyState.Silent;
    }

    // What was refused is not tried again before it changes. What cannot be a key or a number is not sent.
    private bool Accepted(string user, string secret)
    {
        if (!secret.All(char.IsAsciiLetterOrDigit)) refused = secret;
        if (user.Length != 17 || !user.All(char.IsAsciiDigit)) nobody = user;
        return refused != secret && nobody != user;
    }

    private async Task<T?> Ask<T>(string secret, string question, Func<JsonElement, T?> read, CancellationToken stop) where T : class
    {
        var answer = await source.Keyed(new(Service + question), stop, ("x-webapi-key", secret)).ConfigureAwait(false);
        if (answer.Result == WebResult.Later) return null;
        if (answer.Result is WebResult.Found or WebResult.Refused && KeyedAnswer.Read(answer.Body, read) is { } value)
        {
            source.Works();
            return value;
        }
        if (nobody != null && nobody == User) return null;
        // A wrong key is answered with a small web page.
        if (answer.Result == WebResult.Denied || answer.Result == WebResult.Refused && answer.Body.AsSpan().IndexOf("key="u8) >= 0) refused = secret;
        else source.Fail("sent no answer that makes sense");
        return null;
    }

    // {"playerstats":{"steamID":"…","gameName":"…","achievements":[{"apiname":"…","achieved":1,"unlocktime":1700000000,"name":"…","description":"…"}],"success":true}}
    private Answer? Progress(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("playerstats", out var stats) || stats.ValueKind != JsonValueKind.Object) return null;
        switch (stats.Text("error"))
        {
            case null: break;
            case var error when error.Contains("not public", StringComparison.OrdinalIgnoreCase): return new(OnlineState.Private, []);
            case var error when error.Contains("no stats", StringComparison.OrdinalIgnoreCase): return new(OnlineState.None, []);
            case var error when error.Contains("SteamID", StringComparison.OrdinalIgnoreCase):
                nobody = User;
                return null;
            default: return null;
        }
        if (!stats.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True) return null;
        Mine[] list = [.. (from one in stats.List("achievements")
                          let id = one.Text("apiname")
                          where !string.IsNullOrEmpty(id)
                          let earned = one.Whole("achieved") == 1
                          select new Mine(id, earned, earned && one.Whole("unlocktime") is > 0 and < 253402300800 and var time ? DateTimeOffset.FromUnixTimeSeconds(time) : null, Filled(one.Text("name")), Filled(one.Text("description"))))
            .DistinctBy(one => one.Id, StringComparer.OrdinalIgnoreCase)];
        return new(list.Length > 0 ? OnlineState.Found : OnlineState.None, list);
    }

    // {"game":{"availableGameStats":{"achievements":[{"name":"…","displayName":"…","hidden":0,"description":"…","icon":"https://…","icongray":"https://…"}]}}}
    private static Listed[]? Schema(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("game", out var game) || game.ValueKind != JsonValueKind.Object) return null;
        if (!game.TryGetProperty("availableGameStats", out var stats)) return [];
        return [.. (from one in stats.List("achievements")
                    let id = one.Text("name")
                    where !string.IsNullOrEmpty(id)
                    let icon = Filled(one.Text("icon"))
                    select new Listed(id, Filled(one.Text("displayName")) ?? ProgressFile.Readable(id), Filled(one.Text("description")) ?? "", one.Whole("hidden") == 1, icon, Filled(one.Text("icongray")) ?? icon))
            .DistinctBy(one => one.Id, StringComparer.OrdinalIgnoreCase)];
    }

    private static string? Filled(string? text) => text?.Trim() is { Length: > 0 } filled ? filled : null;
    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
