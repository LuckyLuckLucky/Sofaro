using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Igdb;

// The database IGDB with the key of the player. Four questions in a second are allowed.
// The key is read when a token is needed and goes only into the body for Twitch. The token stays in memory.
internal sealed class IgdbClient(HttpClient http, TimeProvider clock, ISecretStore secrets)
{
    private static readonly Uri TokenAddress = new("https://id.twitch.tv/oauth2/token");
    private readonly WebSource twitch = new(http, clock, new("Twitch", ["id.twitch.tv"], TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), 1, 64 * 1024));
    private readonly WebSource igdb = new(http, clock, new("IGDB", ["api.igdb.com"], TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(260), 2, 16 * 1024 * 1024));
    private readonly SemaphoreSlim gate = new(1);
    private (string Id, string Token)? pass;
    private (string Id, string Secret)? used, refused; // With which key the pass was made, and which one was not accepted. Another one is tried at once.

    internal bool HasKey => Key != null;
    private (string Id, string Secret)? Key => secrets.Read(SecretNames.IgdbClientId) is { } id && secrets.Read(SecretNames.IgdbClientSecret) is { } secret ? (id, secret) : null;
    internal IEnumerable<string> Problems => new[] { twitch.Problem, igdb.Problem }.OfType<string>().Concat(refused != null && refused == Key ? ["IGDB: the key was not accepted"] : []);

    // Null when there is no answer now. What is an answer is always a list.
    internal async Task<JsonElement[]?> Ask(string table, string question, CancellationToken stop)
    {
        for (int i = 0; i < 2; i++)
        {
            if (await Pass(stop).ConfigureAwait(false) is not { } now) return null;
            var answer = await igdb.Post(new($"https://api.igdb.com/v4/{table}"), () => new(HttpMethod.Post, (Uri?)null)
            {
                Headers = { { "Client-ID", now.Id }, { "Authorization", "Bearer " + now.Token }, { "Accept", "application/json" } },
                Content = new StringContent(question, Encoding.UTF8, new MediaTypeHeaderValue("text/plain"))
            }, stop).ConfigureAwait(false);
            if (answer.Result == WebResult.Denied)
            {
                // A token can end before its time. Once.
                await Forget(now, stop).ConfigureAwait(false);
                continue;
            }
            if (answer.Result != WebResult.Found)
            {
                if (answer.Result != WebResult.Later) igdb.Fail("sent no answer that makes sense");
                return null;
            }
            try
            {
                using var json = JsonDocument.Parse(answer.Body);
                if (json.RootElement.ValueKind == JsonValueKind.Array)
                {
                    igdb.Works();
                    return [.. json.RootElement.EnumerateArray().Select(one => one.Clone())];
                }
            }
            catch (JsonException) { }
            igdb.Fail("sent no answer that makes sense");
            return null;
        }
        refused = used;
        return null;
    }

    // For the page of the keys: whether Twitch accepts it. Here its code says it plainly, and a pass that was made is not needed.
    internal async Task<KeyState> Check(CancellationToken stop)
    {
        if (Key is not { } key) return KeyState.Half;
        var asked = new WebSource(http, clock, new("Twitch", ["id.twitch.tv"], TimeSpan.FromSeconds(30), TimeSpan.Zero, 1, 64 * 1024) { Explains = [400, 403] });
        var answer = await asked.Post(TokenAddress, () => Question(key), stop).ConfigureAwait(false);
        return answer.Result switch { WebResult.Found => KeyState.Works, WebResult.Denied or WebResult.Refused => KeyState.Refused, _ => KeyState.Silent };
    }

    // In the body. IGDB's own example puts it into the address, and addresses end up in logs.
    private static HttpRequestMessage Question((string Id, string Secret) key) => new(HttpMethod.Post, (Uri?)null)
    {
        Content = new FormUrlEncodedContent([new("client_id", key.Id), new("client_secret", key.Secret), new("grant_type", "client_credentials")])
    };

    private async Task Forget((string, string) old, CancellationToken stop)
    {
        await gate.WaitAsync(stop).ConfigureAwait(false);
        if (pass == old) pass = null;
        gate.Release();
    }

    // One for the whole session. A key that Twitch refuses is not tried again before it changes.
    private async Task<(string Id, string Token)?> Pass(CancellationToken stop)
    {
        await gate.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            if (Key is not { } key || key == refused) return null;
            if (pass != null && used == key) return pass;
            (pass, used) = (null, key);
            var answer = await twitch.Post(TokenAddress, () => Question(key), stop).ConfigureAwait(false);
            // A wrong id is 400 and a wrong key 403. Both look like trouble of the service, so it rests and is asked again later.
            if (answer.Result == WebResult.Denied) refused = key;
            if (answer.Result != WebResult.Found) return null;
            try
            {
                using var json = JsonDocument.Parse(answer.Body);
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("access_token", out var token) && token.ValueKind == JsonValueKind.String &&
                    token.GetString() is { Length: > 0 } text && text.All(char.IsAsciiLetterOrDigit))
                {
                    twitch.Works();
                    return pass = (key.Id, text);
                }
            }
            catch (JsonException) { }
            twitch.Fail("sent no answer that makes sense");
            return null;
        }
        finally { gate.Release(); }
    }
}
