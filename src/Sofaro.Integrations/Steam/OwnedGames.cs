using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Steam;

/// <summary>All games that the player owns at Steam, with a key of the player. Asked only when the page "Install a game" is open, once a day at most.</summary>
public sealed class OwnedGames(HttpClient http, TimeProvider clock, ISecretStore secrets, string profile)
{
    private sealed record Game(uint Id, string Name);
    // Whose list it is stands there as a hash, so another player never sees it.
    private sealed record Kept(string Player, DateTimeOffset At, Game[] Games);

    private readonly WebSource source = new(http, clock, new("Steam", ["api.steampowered.com"], TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), 1, 16 * 1024 * 1024));
    private readonly string file = Path.Combine(profile, "lookup", "owned.json");

    private string? Value(string name) => secrets.Read(name)?.Trim() is { Length: > 0 } value ? value : null;
    public bool HasKey => Value(SecretNames.SteamApiKey) != null && Value(SecretNames.SteamId64) != null;

    // Without an answer the list from the last time. It never throws for the network or the disk.
    public async Task<InstallOffer[]> Get(CancellationToken stop)
    {
        if (Value(SecretNames.SteamApiKey) is not { } key || Value(SecretNames.SteamId64) is not { } user || !key.All(char.IsAsciiLetterOrDigit) || user.Length != 17 || !user.All(char.IsAsciiDigit)) return [];
        var player = Achievements.KeyedAnswer.Player("steam", user);
        var kept = CacheFile.Read<Kept>(file) is { } one && one.Player == player ? one : null;
        if (!Achievements.KeyedAnswer.Within(kept?.At, clock.GetUtcNow(), TimeSpan.FromDays(1)))
        {
            // The key goes into a header. The number of the player can only stand in the address.
            var answer = await source.Keyed(new($"https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?steamid={user}&include_appinfo=true&include_played_free_games=true"), stop, ("x-webapi-key", key)).ConfigureAwait(false);
            if (answer.Result == WebResult.Found && Achievements.KeyedAnswer.Read(answer.Body, Parse) is { Length: > 0 } games)
            {
                source.Works();
                kept = new(player, clock.GetUtcNow(), games);
                try { CacheFile.Write(file, kept); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Asked again next time.
            }
        }
        return [.. (kept?.Games ?? []).Select(game => new InstallOffer(LibrarySources.Steam, $"{game.Id}", game.Name))];
    }

    // {"response":{"game_count":2,"games":[{"appid":10,"name":"Counter-Strike",…}]}}. A private profile has an empty answer.
    private static Game[]? Parse(JsonElement root) => root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object ? null
        : [.. from game in response.List("games")
              let id = game.Number("appid")
              let name = SteamGames.Clean(game.Text("name"))
              where id is > 0 and <= uint.MaxValue && !string.IsNullOrWhiteSpace(name)
              select new Game((uint)id.Value, name)];
}
