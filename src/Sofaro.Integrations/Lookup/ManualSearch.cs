using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sofaro.Core;

namespace Sofaro.Integrations.Lookup;

/// <summary>Manuals from the internet, only when the player asks for one of this game. Steam has those that the makers of a PC game gave it, the Internet Archive has
/// scans of old ones. Neither needs a key. The file goes into Sofaro's own folder, and nothing of it is ever passed on. Tried with real answers in December 2026.</summary>
public sealed class ManualSearch(HttpClient http, TimeProvider clock, string folder)
{
    private const long Largest = 300L << 20, Reserve = 1L << 30;
    private const int Most = 6, Asked = 60, Redirects = 4, Tries = 3;
    private readonly WebSource archive = new(http, clock, new("Internet Archive", ["archive.org"], TimeSpan.FromSeconds(25), TimeSpan.FromMilliseconds(400), 2, 6 << 20));

    // So long nobody has to say anything while a file comes.
    internal TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(30);
    internal TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(2);

    public string FolderOf(string game) => Path.Combine(folder, "manuals", CoverPalette.FileStem(game));

    // What was loaded for one of these ids. Language decides the order, as for those that lie with a game.
    public string[] Loaded(IEnumerable<string> ids) => [.. ids.Select(FolderOf).Where(Directory.Exists).SelectMany(place => Directory.GetFiles(place, "*.pdf")).Order(StringComparer.OrdinalIgnoreCase)];

    // Console: "PC" or one of ours, null when nobody knows. Problem: somebody could not be asked, and nothing was found elsewhere.
    public async Task<(ManualOffer[] Offers, string? Problem)> Find(string title, string? console, uint? steam, string language, CancellationToken stop)
    {
        List<ManualOffer> found = [];
        bool silent = false;
        if (steam is { } app)
            try { if (await OfSteam(app, title, stop).ConfigureAwait(false) is { } own) found.Add(own); }
            catch (Exception error) when (Passing(error, stop)) { silent = true; }
        var words = ManualNames.Words(title);
        if (words.Length > 0)
        {
            var (offers, answered) = await OfArchive(title, words, console, language, stop).ConfigureAwait(false);
            found.AddRange(offers);
            silent |= !answered;
        }
        return ([.. found], found.Count == 0 && silent ? Say.It("Nobody answers right now. Try it again later.") : null);
    }

    private static bool Passing(Exception error, CancellationToken stop) => error is HttpRequestException or IOException or InvalidDataException || error is OperationCanceledException && !stop.IsCancellationRequested;

    // It leads to a file when there is one, and to the front page of the store otherwise.
    private async Task<ManualOffer?> OfSteam(uint app, string title, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var first = await http.SendAsync(new(HttpMethod.Get, new Uri($"https://store.steampowered.com/manual/{app}/")), HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        if (first.Headers.Location is not { IsAbsoluteUri: true } file || !Allowed(file) || !file.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return null;
        using var second = await http.SendAsync(new(HttpMethod.Head, file), HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        if (!second.IsSuccessStatusCode || second.Content.Headers.ContentLength is not (> 0 and <= Largest and var size)) return null;
        return new(title, "Steam", file, size, Local.ManualFiles.Language(file.AbsolutePath));
    }

    private async Task<(ManualOffer[] Offers, bool Answered)> OfArchive(string title, string[] words, string? console, string language, CancellationToken stop)
    {
        var places = console == null ? "(consolemanuals OR gamemanuals)" : console is "PC" or "DOS" or "ScummVM" ? "gamemanuals" : "consolemanuals";
        var question = $"collection:{places} AND mediatype:texts AND title:({string.Join(' ', words)})";
        var answer = await archive.Get(new($"https://archive.org/advancedsearch.php?q={Uri.EscapeDataString(question)}&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=language&rows={Asked}&output=json"), stop).ConfigureAwait(false);
        if (answer.Result != WebResult.Found) return ([], answer.Result is WebResult.NotFound or WebResult.Unusable);
        List<(string Id, string Title, string? Language)> fits = [];
        try
        {
            using var json = JsonDocument.Parse(answer.Body);
            foreach (var one in json.RootElement.GetProperty("response").GetProperty("docs").EnumerateArray())
                if (Text(one, "identifier") is { } id && id.All(sign => char.IsAsciiLetterOrDigit(sign) || sign is '-' or '_' or '.') && Text(one, "title") is { } name && ManualNames.Fits(name, title, console))
                    fits.Add((id, name, ManualNames.Language(Text(one, "language"), name)));
            archive.Works();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            archive.Fail("sent something odd");
            return ([], false);
        }
        // First the language of the player, then English, then what says nothing. Among them those that name the console.
        var best = fits.OrderBy(one => one.Language == language ? 0 : one.Language == "en" ? 1 : one.Language == null ? 2 : 3).ThenBy(one => console != null && ManualNames.Names(one.Title, console) ? 0 : 1).Take(Most);
        var offers = await Task.WhenAll(best.Select(one => Item(one.Id, one.Title, one.Language, stop))).ConfigureAwait(false);
        return ([.. offers.OfType<ManualOffer>()], true);
    }

    // Its files. The one that was given to the archive comes before those that it made out of it.
    private async Task<ManualOffer?> Item(string id, string title, string? language, CancellationToken stop)
    {
        var answer = await archive.Get(new($"https://archive.org/metadata/{id}"), stop).ConfigureAwait(false);
        if (answer.Result != WebResult.Found) return null;
        try
        {
            using var json = JsonDocument.Parse(answer.Body);
            var root = json.RootElement;
            // Only to be borrowed, or taken away.
            if (root.TryGetProperty("is_dark", out var dark) && dark.ValueKind == JsonValueKind.True || root.TryGetProperty("metadata", out var about) && Text(about, "access-restricted-item") == "true") return null;
            return root.GetProperty("files").EnumerateArray().Select(file => (Name: Text(file, "name"), Size: long.TryParse(Text(file, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out long size) ? size : 0,
                    Sha1: Text(file, "sha1"), Original: Text(file, "source") == "original", Hidden: Text(file, "private") == "true"))
                .Where(file => file.Name?.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) == true && file.Size is > 1000 and <= Largest && !file.Hidden)
                .OrderByDescending(file => file.Original).ThenByDescending(file => file.Size)
                .Select(file => new ManualOffer(title.Trim().TrimEnd(';', '.'), "Internet Archive", new($"https://archive.org/download/{id}/{string.Join('/', file.Name!.Split('/').Select(Uri.EscapeDataString))}"), file.Size, language, file.Sha1))
                .FirstOrDefault();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or UriFormatException) { return null; }
    }

    // Some of its answers have a list where others have one text.
    private static string? Text(JsonElement of, string name) => !of.TryGetProperty(name, out var value) ? null : value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Array when value.GetArrayLength() > 0 && value[0].ValueKind == JsonValueKind.String => value[0].GetString(),
        _ => null
    };

    // Progress goes from 0 to 1. The file lies whole in the folder of this game, or Problem says why not.
    public async Task<(string? File, string? Problem)> Load(string game, ManualOffer offer, Action<double> progress, CancellationToken stop)
    {
        var place = FolderOf(game);
        var name = string.Concat($"{offer.Title}{(offer.Language == null ? "" : $" ({offer.Language})")}".Select(sign => char.IsControl(sign) || Path.GetInvalidFileNameChars().Contains(sign) ? ' ' : sign)).Trim().TrimEnd('.');
        var target = Path.Combine(place, $"{(name.Length > 100 ? name[..100].TrimEnd() : name.Length == 0 ? "Manual" : CoverPalette.FileStem(name))}.pdf");
        var part = Path.Combine(place, $"{Guid.NewGuid():N}.part");
        try
        {
            if (File.Exists(target)) return (target, null);
            if (offer.Size is <= 0 or > Largest) return (null, Say.It("The file has a strange size. Nothing was loaded."));
            Directory.CreateDirectory(place);
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(place))!).AvailableFreeSpace < offer.Size + Reserve) return (null, Say.It("There is not enough room on the drive."));
            for (int tries = 1; ; tries++)
                try
                {
                    if (!await Fetch(offer, part, progress, stop).ConfigureAwait(false)) return (null, Say.It("What came is not this manual. It was thrown away."));
                    File.Move(part, target, false);
                    return (target, null);
                }
                // The archive leads to another of its PCs each time, and some of them do not answer.
                catch (Exception error) when (tries < Tries && Passing(error, stop) && error is not InvalidDataException)
                {
                    Trace.TraceWarning($"Loading a manual, try {tries}: {error.Message}");
                    await Task.Delay(Pause, stop).ConfigureAwait(false);
                }
                finally { File.Delete(part); }
        }
        catch (Exception error) when (Passing(error, stop) || error is UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Loading a manual: {error.Message}");
            return (null, Say.It("It could not be loaded. Try it again later."));
        }
    }

    private async Task<bool> Fetch(ManualOffer offer, string part, Action<double> progress, CancellationToken stop)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
        idle.CancelAfter(Silence);
        using var answer = await Send(offer.Address, idle.Token).ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();
        using var body = await answer.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1); // The archive names no better one. It is against damage, not against somebody bad.
        using var to = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var data = new byte[1 << 16];
        long done = 0;
        var begin = new MemoryStream();
        while (true)
        {
            idle.CancelAfter(Silence);
            int count = await body.ReadAsync(data, idle.Token).ConfigureAwait(false);
            if (count == 0) break;
            if ((done += count) > offer.Size) return false;
            if (begin.Length < 1024) begin.Write(data, 0, (int)Math.Min(count, 1024 - begin.Length));
            to.Write(data, 0, count);
            hash.AppendData(data, 0, count);
            progress(done / (double)offer.Size);
        }
        to.Flush(true);
        // A page that says "please log in" is no manual.
        return done == offer.Size && begin.GetBuffer().AsSpan(0, (int)begin.Length).IndexOf("%PDF-"u8) >= 0 && (offer.Sha1 == null || Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(offer.Sha1, StringComparison.OrdinalIgnoreCase));
    }

    // Followed here, and only to places of the two. The archive keeps its files on many PCs of its own.
    private async Task<HttpResponseMessage> Send(Uri address, CancellationToken stop)
    {
        for (int hop = 0; hop <= Redirects; hop++)
        {
            if (!Allowed(address)) throw new InvalidDataException("led to an unexpected address");
            var response = await http.SendAsync(new(HttpMethod.Get, address), HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect) || response.Headers.Location is not { } next) return response;
            response.Dispose();
            address = next.IsAbsoluteUri ? next : new(address, next);
        }
        throw new HttpRequestException("led in circles");
    }

    private static readonly string[] Ends = ["archive.org", "steamstatic.com"];
    private static bool Allowed(Uri address) => address is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "" } &&
        Ends.Any(end => address.Host.Equals(end, StringComparison.OrdinalIgnoreCase) || address.Host.EndsWith("." + end, StringComparison.OrdinalIgnoreCase));

    public static HttpClient CreateClient() => WebSource.CreateClient();
}
