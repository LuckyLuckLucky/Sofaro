using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Facts;

// Steam: the number of the game there, when it is known. It is certain, a name is not.
public sealed record GridQuestion(string Name, uint? Steam);

// The website SteamGridDB with the key of the player, which goes only into a header.
internal sealed class GridClient(HttpClient http, TimeProvider clock, ISecretStore secrets)
{
    private const string Name = "SteamGridDB", Service = "https://www.steamgriddb.com/api/v2/";
    private readonly WebSource source = new(http, clock, new(Name, ["www.steamgriddb.com"], TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(350), 1, 8 * 1024 * 1024));
    // The pictures lie elsewhere and need no key.
    private readonly WebSource pictures = new(http, clock, new(Name, ["cdn.steamgriddb.com", "cdn2.steamgriddb.com"], TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(100), 1, 24 * 1024 * 1024));
    private readonly Dictionary<GridQuestion, long> games = [];
    private string? refused; // Another key is tried at once.

    private string? Key => secrets.Read(SecretNames.SteamGridDbKey)?.Trim() is { Length: > 0 } value ? value : null;
    // A key is letters and digits. Anything else would not even fit into the header.
    internal bool HasKey => Key is { } key && key != refused && key.All(char.IsAsciiLetterOrDigit);

    internal async Task<KeyState> Check(CancellationToken stop)
    {
        if (Key is not { } key) return KeyState.Half;
        if (!key.All(char.IsAsciiLetterOrDigit)) return KeyState.Refused;
        refused = null;
        return (await Ask("search/autocomplete/portal", stop).ConfigureAwait(false)).Result switch
        {
            WebResult.Found or WebResult.NotFound => KeyState.Works, WebResult.Denied => KeyState.Refused, _ => KeyState.Silent
        };
    }

    // The address of the best picture. Found without one: it was asked and has none.
    internal Task<(WebResult Result, Uri? Address)> Best(GridQuestion question, bool logo, CancellationToken stop) =>
        Best(question, logo ? "logos/game/{0}?types=static&mimes=image/png" : "heroes/game/{0}?types=static&mimes=image/png,image/jpeg", logo, stop);

    // A cover stands upright and has the title on it.
    internal Task<(WebResult Result, Uri? Address)> Cover(GridQuestion question, CancellationToken stop) =>
        Best(question, "grids/game/{0}?dimensions=600x900,660x930,342x482&styles=alternate,material,white_logo&types=static&mimes=image/png,image/jpeg", true, stop);

    // Titled: words stand on it, so its language counts.
    private async Task<(WebResult Result, Uri? Address)> Best(GridQuestion question, string place, bool titled, CancellationToken stop)
    {
        var (result, game) = await Game(question, stop).ConfigureAwait(false);
        if (game is not { } id) return (result, null);
        var answer = await Ask(string.Format(System.Globalization.CultureInfo.InvariantCulture, place, id), stop).ConfigureAwait(false);
        if (answer.Result != WebResult.Found) return (answer.Result, null);
        // What people liked best. A logo in English before one in another language.
        var best = answer.Data.Where(one => !Yes(one, "nsfw") && !Yes(one, "humor"))
            .OrderBy(one => titled && one.Text("language") is { } language && language != "en").ThenByDescending(one => one.Number("score") ?? 0)
            .Select(one => Uri.TryCreate(one.Text("url"), UriKind.Absolute, out var address) ? address : null).FirstOrDefault(address => address != null);
        return (WebResult.Found, best);
    }

    internal Task<WebAnswer> Picture(Uri address, CancellationToken stop) => pictures.Get(address, stop);

    private async Task<(WebResult Result, long? Id)> Game(GridQuestion question, CancellationToken stop)
    {
        if (games.TryGetValue(question, out long known)) return (WebResult.Found, known);
        long? id = null;
        if (question.Steam is { } app)
        {
            var one = await Ask($"games/steam/{app}", stop).ConfigureAwait(false);
            if (one.Result is not (WebResult.Found or WebResult.NotFound)) return (one.Result, null);
            id = one.Data.FirstOrDefault() is { ValueKind: JsonValueKind.Object } game ? game.Number("id") : null;
        }
        if (id == null)
        {
            var name = NameKey.Short(question.Name).Trim();
            var key = NameKey.Of(name);
            if (key.Length == 0) return (WebResult.NotFound, null);
            var hits = await Ask($"search/autocomplete/{Uri.EscapeDataString(name)}", stop).ConfigureAwait(false);
            if (hits.Result != WebResult.Found) return (hits.Result, null);
            // Only the same name. A wrong logo is worse than none.
            id = hits.Data.FirstOrDefault(one => one.Text("name") is { } theirs && NameKey.Of(theirs) == key) is { ValueKind: JsonValueKind.Object } hit ? hit.Number("id") : null;
        }
        if (id == null) return (WebResult.NotFound, null);
        games[question] = id.Value;
        return (WebResult.Found, id);
    }

    private static bool Yes(JsonElement from, string name) => from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    // {"success":true,"data":[…]}, and one object instead of the list when it is asked for one game.
    private async Task<(WebResult Result, JsonElement[] Data)> Ask(string question, CancellationToken stop)
    {
        if (!HasKey || Key is not { } key) return (WebResult.Denied, []);
        var answer = await source.Keyed(new(Service + question), stop, ("Authorization", "Bearer " + key)).ConfigureAwait(false);
        if (answer.Result == WebResult.Denied) refused = key;
        if (answer.Result != WebResult.Found) return (answer.Result, []);
        try
        {
            using var json = JsonDocument.Parse(answer.Body);
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("data", out var data) && data.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
            {
                source.Works();
                return (WebResult.Found, data.ValueKind == JsonValueKind.Object ? [data.Clone()] : [.. data.EnumerateArray().Where(one => one.ValueKind == JsonValueKind.Object).Select(one => one.Clone())]);
            }
        }
        catch (JsonException) { }
        source.Fail("sent no answer that makes sense");
        return (WebResult.Later, []);
    }
}
