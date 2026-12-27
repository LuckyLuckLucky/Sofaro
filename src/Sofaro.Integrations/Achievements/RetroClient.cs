using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Achievements;

// The website RetroAchievements with the key of the player. It accepts the key only in the address. So an address is built where it is
// sent, goes nowhere but to WebSource, and nothing that is said about trouble is made from it.
internal sealed class RetroClient(HttpClient http, TimeProvider clock, ISecretStore secrets, string profile)
{
    private const string Name = "RetroAchievements";
    // The list of a large console has some megabytes. Nobody there names a limit, only that one should be reasonable.
    private readonly WebSource source = new(http, clock, new(Name, ["retroachievements.org"], TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), 1, 32 * 1024 * 1024));
    private readonly string file = Path.Combine(profile, "lookup", "retro", "player.json");
    private sealed record Known(string Player, string Ulid);
    private string? refused, nobody; // The key and the name that were not accepted. Another one is tried at once.
    private Known? known;

    private string? Key => Value(SecretNames.RetroAchievementsApiKey);
    private string? User => Value(SecretNames.RetroAchievementsUser);
    private string? Value(string name) => secrets.Read(name)?.Trim() is { Length: > 0 } value ? value : null;

    internal bool HasKey => Key != null && User != null;
    // Null without a name. Results are kept for this player.
    internal string? Player => User is { } user ? KeyedAnswer.Player("retro", user) : null;
    internal string? Problem => refused != null && refused == Key ? $"{Name}: the key was not accepted" : nobody != null && nobody == User ? $"{Name}: nobody there has this user name" : source.Problem;

    // NotFound: there is no such thing. Everything else without a value is no answer. The question is written without the key.
    internal async Task<(WebResult Result, T? Value)> Ask<T>(string page, string question, Func<JsonElement, T?> read, CancellationToken stop) where T : class
    {
        if (Key is not { } key || key == refused) return (WebResult.Denied, null);
        var answer = await source.Keyed(new($"https://retroachievements.org/API/{page}.php?{question}&y={Uri.EscapeDataString(key)}"), stop).ConfigureAwait(false);
        switch (answer.Result)
        {
            case WebResult.Denied:
                refused = key;
                return (WebResult.Denied, null);
            case WebResult.Later or WebResult.NotFound:
                return (answer.Result, null);
            case WebResult.Found when KeyedAnswer.Read(answer.Body, read) is { } value:
                source.Works();
                return (WebResult.Found, value);
        }
        source.Fail("sent no answer that makes sense");
        return (WebResult.Later, null);
    }

    // For the page of the keys. The name is asked for again, also when it is known.
    internal async Task<KeyState> Check(CancellationToken stop)
    {
        if (User is not { } user || Key == null) return KeyState.Half;
        var (result, _) = await Ask("API_GetUserProfile", $"u={Uri.EscapeDataString(user)}", root => root.Text("ULID"), stop).ConfigureAwait(false);
        return result switch { WebResult.Found => KeyState.Works, WebResult.Denied => KeyState.Refused, WebResult.NotFound => KeyState.Unknown, _ => KeyState.Silent };
    }

    // A name can be changed there, this number stays. So the name is sent once.
    internal async Task<(WebResult Result, string? Ulid)> Ulid(CancellationToken stop)
    {
        if (User is not { } user || user == nobody) return (WebResult.Denied, null);
        var player = KeyedAnswer.Player("retro", user);
        known ??= CacheFile.Read<Known>(file);
        if (known?.Player == player && IsUlid(known.Ulid)) return (WebResult.Found, known.Ulid);
        var (result, ulid) = await Ask("API_GetUserProfile", $"u={Uri.EscapeDataString(user)}", root => root.Text("ULID") is { } text && IsUlid(text) ? text : null, stop).ConfigureAwait(false);
        if (result == WebResult.NotFound) nobody = user;
        if (ulid == null) return (result, null);
        known = new(player, ulid);
        try { CacheFile.Write(file, known); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Asked again after the next start.
        return (result, ulid);
    }

    private static bool IsUlid(string? text) => text is { Length: 26 } && text.All(char.IsAsciiLetterOrDigit);
}
