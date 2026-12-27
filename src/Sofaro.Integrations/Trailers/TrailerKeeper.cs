using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Trailers;

// Left: so many are still missing, because there was no answer or no room.
// Problem is for the player, Detail for the log.
public sealed record KeepResult(int Kept, int Left, string? Problem)
{
    public string? Detail { get; init; }
}

/// <summary>Loads trailers of Steam to keep them, one piece after the other. It can stop anywhere and goes on with the first
/// missing piece. Only one Run at a time.</summary>
public sealed class TrailerKeeper
{
    private const int Height = 720;
    private static readonly string[] Hosts = ["video.akamai.steamstatic.com", "video.fastly.steamstatic.com", "video.cloudflare.steamstatic.com"];
    public const long Most = 10L << 30, Least = 5L << 30;
    private readonly WebSource web;
    private readonly TrailerShelf shelf;
    private readonly Func<long> free;
    private readonly HashSet<string> refused = new(StringComparer.Ordinal); // Until the next start.
    private readonly long most;

    public TrailerKeeper(HttpClient http, TimeProvider clock, TrailerShelf shelf, string profile) : this(http, clock, shelf, () => Space.Free(profile)) { }

    // One request at a time and with the patience of all sources. A trailer somebody watches has a source of its own.
    internal TrailerKeeper(HttpClient http, TimeProvider clock, TrailerShelf shelf, Func<long> free, long most = Most)
    {
        web = new(http, clock, new("Steam trailers", Hosts, TimeSpan.FromSeconds(60), TimeSpan.Zero, 1, 32 * 1024 * 1024));
        (this.shelf, this.free, this.most) = (shelf, free, most);
    }

    public async Task<KeepResult> Run((string Id, string Address)[] wanted, CancellationToken stop)
    {
        int kept = 0, left = 0;
        string? problem = null, detail = null;
        bool later = false;
        try { shelf.Tidy(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Next time.
        foreach (var (id, address) in wanted)
        {
            stop.ThrowIfCancellationRequested();
            if (!TrailerShelf.IsName(id) || !SteamTrailer.Knows(address) || !Hosts.Contains(new Uri(address).Host) || shelf.Of(id)?.Address == TrailerShelf.Plain(address) || refused.Contains(address)) continue;
            problem ??= free() < Least ? "Less than 5 GB are free, so no more trailers are kept." : shelf.Bytes >= most ? "10 GB of trailers are kept. That is the limit." : null;
            // Without an answer the next ones get none either.
            if (problem != null || later)
            {
                left++;
                continue;
            }
            try
            {
                if (await One(id, new(address), stop).ConfigureAwait(false) is not { } whole) (left, later) = (left + 1, true);
                else if (whole) kept++;
                else refused.Add(address);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                (problem, detail) = ("A trailer could not be saved.", error.Message);
                left++;
            }
        }
        shelf.Look();
        if (problem == null && left > 0) (problem, detail) = ("Steam does not answer right now. Sofaro tries again later.", web.Problem);
        return new(kept, left, problem) { Detail = detail };
    }

    // False: this video is not one that can be kept. Null: later.
    private async Task<bool?> One(string id, Uri address, CancellationToken stop)
    {
        string folder = shelf.Folder(id) + TrailerShelf.Loading, note = Path.Combine(folder, TrailerShelf.NoteName), plain = TrailerShelf.Plain(address.AbsoluteUri);
        // Half of another video, for example after a new address.
        if (Directory.Exists(folder) && !(File.Exists(note) && File.ReadAllText(note) == plain)) TrailerShelf.Clear(folder);
        Directory.CreateDirectory(folder);
        if (!File.Exists(note)) CacheFile.Write(note, System.Text.Encoding.UTF8.GetBytes(plain));
        var data = await Get(Path.Combine(folder, TrailerShelf.ListName), address).ConfigureAwait(false);
        if (data.Result == WebResult.Later) return null;
        if (data.Result != WebResult.Found || TrailerList.Read(address, data.Body) is not { } list) return Refuse();
        var size = list.Sizes.LastOrDefault(size => size.Height <= Height) ?? list.Sizes[0];
        long bytes = 0;
        foreach (var stream in new[] { size.Id, list.Sound }.OfType<string>())
            for (int i = 0; i <= list.Pieces; i++)
            {
                stop.ThrowIfCancellationRequested();
                var piece = await Get(TrailerShelf.Piece(folder, stream, i), list.Piece(stream, i)).ConfigureAwait(false);
                if (piece.Result == WebResult.Later) return null;
                if (piece.Result != WebResult.Found) return Refuse(); // A video with a hole is not kept.
                bytes += piece.Body.Length;
            }
        stop.ThrowIfCancellationRequested(); // Somebody may be opening the old one right now.
        shelf.Add(id, new(plain, size.Id, bytes));
        return true;

        bool Refuse()
        {
            TrailerShelf.Clear(folder);
            return false;
        }

        async Task<WebAnswer> Get(string file, Uri from)
        {
            if (File.Exists(file)) return new(WebResult.Found, File.ReadAllBytes(file));
            var answer = await web.Get(from, stop).ConfigureAwait(false);
            if (answer.Result != WebResult.Found) return answer;
            web.Works();
            CacheFile.Write(file, answer.Body);
            return answer;
        }
    }
}
