using Sofaro.Core;
using System.Globalization;
using System.Text.Json;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Facts;

// Language as Steam writes it, country as two letters. Both come from the settings of the player.
public sealed record StoreLocale(string Language, string Country)
{
    // Tag is a language like "de" or "pt-BR". What Steam does not have becomes English.
    public static StoreLocale Of(string tag, string country)
    {
        tag = tag.Replace('_', '-').ToLowerInvariant();
        var language = tag switch
        {
            "pt-br" => "brazilian",
            "es-419" or "es-mx" or "es-ar" or "es-cl" or "es-co" => "latam",
            _ when tag.StartsWith("zh", StringComparison.Ordinal) => tag.Contains("tw") || tag.Contains("hk") || tag.Contains("hant") ? "tchinese" : "schinese",
            _ => tag.Split('-')[0] switch
            {
                "de" => "german", "fr" => "french", "it" => "italian", "es" => "spanish", "pt" => "portuguese", "nl" => "dutch", "pl" => "polish",
                "ru" => "russian", "uk" => "ukrainian", "tr" => "turkish", "ja" => "japanese", "ko" => "koreana", "cs" => "czech", "hu" => "hungarian",
                "sv" => "swedish", "da" => "danish", "fi" => "finnish", "no" or "nb" or "nn" => "norwegian", "ro" => "romanian", "bg" => "bulgarian",
                "el" => "greek", "th" => "thai", "vi" => "vietnamese", "id" => "indonesian", "ar" => "arabic", _ => "english"
            }
        };
        return new(language, country is { Length: 2 } && country.All(char.IsAsciiLetter) ? country.ToUpperInvariant() : "US");
    }
}

// The public pages of the Steam store. No account and no key.
internal sealed class SteamStore(HttpClient http, TimeProvider clock, StoreLocale locale)
{
    internal sealed record Item(uint Id, string Name, bool Game, string? Description, DateOnly? Released, Uri? Cover)
    {
        internal Uri? Hero { get; init; } // The large picture of the library, without letters on it.
    }
    // Closed: Steam does not show the page in this country, or not any more. That says nothing about the game.
    internal sealed record Page(string? Genre, string? Description, string? Video, bool Closed = false);
    internal sealed record Answer<T>(WebResult Result, T? Value = default);

    // About 200 questions in five minutes are allowed.
    private readonly WebSource store = new(http, clock, new("Steam store", ["store.steampowered.com"], TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(1.6), 1, 8 * 1024 * 1024));
    private readonly WebSource items = new(http, clock, new("Steam", ["api.steampowered.com"], TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(1), 1, 8 * 1024 * 1024));
    private readonly WebSource pictures = new(http, clock, new("Steam pictures", ["shared.akamai.steamstatic.com"], TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(500), 2, 16 * 1024 * 1024));

    internal IEnumerable<string> Problems => new[] { store.Problem, items.Problem, pictures.Problem }.OfType<string>();

    // The names are asked in English first, because folders mostly have them, then in the language of the player.
    internal async Task<Answer<StoreTitle.Hit>> Search(string title, CancellationToken stop)
    {
        foreach (var language in new[] { "english", locale.Language }.Distinct())
        {
            var answer = await Ask(store, $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(NameKey.Short(title))}&l={language}&cc={locale.Country}", root =>
                !root.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array ? null : (List<StoreTitle.Hit>)
                    [.. list.EnumerateArray().Where(item => Text(item, "type") is null or "app" && Number(item, "id") is > 0 and <= uint.MaxValue && Text(item, "name") != null)
                        .Select(item => new StoreTitle.Hit((uint)Number(item, "id")!, Text(item, "name")!))], stop).ConfigureAwait(false);
            if (answer.Result == WebResult.Later) return new(WebResult.Later);
            if (StoreTitle.Choose(title, answer.Value ?? []) is { } hit) return new(WebResult.Found, hit);
        }
        return new(WebResult.NotFound);
    }

    // Name, description, date and the place of the cover. Newer covers have a random part in their address, so it has to be asked for.
    internal async Task<Answer<Item>> Get(uint id, CancellationToken stop)
    {
        var question = JsonSerializer.Serialize(new
        {
            ids = new[] { new { appid = id } },
            context = new { language = locale.Language, country_code = locale.Country },
            data_request = new { include_assets = true, include_release = true, include_basic_info = true }
        });
        var answer = await Ask(items, "https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(question), root =>
        {
            if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object) return null;
            var item = response.TryGetProperty("store_items", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().FirstOrDefault(i => Number(i, "id") == id) : default;
            // The answer is fine, and Steam does not have the game or no longer shows it.
            if (Text(item, "name") is not { Length: > 0 } name || Number(item, "success") != 1) return new Item(0, "", false, null, null, null);
            return new Item(id, name, Number(item, "type") == 0, Clean(Text(Part(item, "basic_info"), "short_description")), Released(Part(item, "release")), Place(id, Part(item, "assets"), "library_capsule_2x", "library_capsule")) { Hero = Place(id, Part(item, "assets"), "library_hero_2x", "library_hero") };
        }, stop).ConfigureAwait(false);
        return answer.Value is { Id: 0 } ? new(WebResult.NotFound) : answer;
    }

    // Genres in the language of the player, at most three. A game without any is an answer too.
    // Older games have their description only here.
    internal async Task<Answer<Page>> Details(uint id, CancellationToken stop) =>
        await Ask(store, $"https://store.steampowered.com/api/appdetails?appids={id}&l={locale.Language}&cc={locale.Country}&filters=basic,genres,movies", root =>
        {
            if (!root.TryGetProperty(id.ToString(CultureInfo.InvariantCulture), out var entry) || entry.ValueKind != JsonValueKind.Object) return null;
            if (Part(entry, "success").ValueKind == JsonValueKind.False) return new Page(null, null, null, Closed: true);
            var data = Part(entry, "data");
            var genres = Part(data, "genres") is { ValueKind: JsonValueKind.Array } list
                ? string.Join(", ", list.EnumerateArray().Select(genre => Clean(Text(genre, "description"))).OfType<string>().Distinct().Take(3)) : "";
            return new Page(genres.Length == 0 ? null : genres, Clean(Text(data, "short_description")), Video(Part(data, "movies")));
        }, stop).ConfigureAwait(false);

    // The launch trailer when there is one, otherwise the first that Steam puts in front. Some begin with a clip about prizes.
    private static string? Video(JsonElement movies)
    {
        if (movies.ValueKind != JsonValueKind.Array) return null;
        var all = movies.EnumerateArray().Where(movie => Text(movie, "dash_h264") is { } address && Trailers.SteamTrailer.Knows(address)).ToArray();
        var front = all.Where(movie => Part(movie, "highlight").ValueKind == JsonValueKind.True).ToArray();
        if (front.Length == 0) front = [.. all.Take(1)];
        var best = front.FirstOrDefault(movie => Text(movie, "name")?.Contains("launch trailer", StringComparison.OrdinalIgnoreCase) == true, front.FirstOrDefault());
        return Text(best, "dash_h264");
    }

    internal async Task<WebAnswer> Picture(Uri address, CancellationToken stop)
    {
        var answer = await pictures.Get(address, stop).ConfigureAwait(false);
        if (answer.Result != WebResult.Found) return answer;
        switch (Covers.Picture.Check(answer.Body))
        {
            case Covers.PictureState.Fine:
                pictures.Works();
                return answer;
            case Covers.PictureState.Cut:
                return pictures.Fail("sent half a picture");
            default:
                return WebAnswer.Unusable;
        }
    }

    // Read gives null when the answer is not what Steam normally sends, like "null" when it has had enough.
    private static async Task<Answer<T>> Ask<T>(WebSource source, string address, Func<JsonElement, T?> read, CancellationToken stop) where T : class
    {
        var answer = await source.Get(new(address), stop).ConfigureAwait(false);
        if (answer.Result == WebResult.Found)
        {
            try
            {
                using var json = JsonDocument.Parse(answer.Body);
                if (json.RootElement.ValueKind == JsonValueKind.Object && read(json.RootElement) is { } value)
                {
                    source.Works();
                    return new(WebResult.Found, value);
                }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException) { }
        }
        // These pages always exist. Even "not found" is trouble here and says nothing about a game.
        if (answer.Result != WebResult.Later) source.Fail("sent no answer that makes sense");
        return new(WebResult.Later);
    }

    // The first of these names that Steam has.
    private static Uri? Place(uint id, JsonElement assets, params string[] names)
    {
        var place = Text(assets, "asset_url_format");
        var name = names.Select(one => Text(assets, one)).FirstOrDefault(one => one != null);
        if (name == null || place?.Contains("${FILENAME}") != true) return null;
        return Uri.TryCreate("https://shared.akamai.steamstatic.com/store_item_assets/" + place.Replace("${FILENAME}", name), UriKind.Absolute, out var address) &&
            address.AbsolutePath.StartsWith($"/store_item_assets/steam/apps/{id}/", StringComparison.Ordinal) ? address : null;
    }

    // Games that are older than their page in the store have a date of their own.
    private static DateOnly? Released(JsonElement release)
    {
        long? seconds = Number(release, "original_release_date") is > 0 and var original ? original : Number(release, "steam_release_date");
        return seconds is > 0 and < 7258118400 ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(seconds.Value).UtcDateTime) : null;
    }

    private static JsonElement Part(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var part) ? part : default;

    private static string? Text(JsonElement parent, string name) => Part(parent, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static long? Number(JsonElement parent, string name) =>
        Part(parent, name) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt64(out long value) ? value : null;

    private static string? Clean(string? text)
    {
        text = string.Join(' ', System.Net.WebUtility.HtmlDecode(text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? null : text;
    }
}
