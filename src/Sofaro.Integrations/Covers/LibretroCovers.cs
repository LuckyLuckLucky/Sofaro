using System.Text;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Covers;

internal enum LookupState { Done, NotFound, Later }

// Covers from the libretro thumbnail collection, without an account. The list of names comes from the repositories of
// the collection on GitHub and is kept for a month, so only the pictures themselves are asked for.
internal sealed class LibretroCovers(HttpClient http, TimeProvider clock, string cache, CoverFolder covers)
{
    private const int Tries = 3, Links = 3;
    private static readonly TimeSpan IndexAge = TimeSpan.FromDays(30);

    private readonly WebSource lists = new(http, clock, new("GitHub", ["api.github.com"], TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), 1, 32 * 1024 * 1024));

    // The server of the collection is meant for this, but on 2026-12-22 it answered 404 to everything.
    // The repository has the same pictures, except that links there are only text.
    private readonly WebSource server = new(http, clock, new("libretro", ["thumbnails.libretro.com"], TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(250), 3, 16 * 1024 * 1024));
    private readonly WebSource repository = new(http, clock, new("GitHub pictures", ["raw.githubusercontent.com"], TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(250), 3, 16 * 1024 * 1024));

    internal IEnumerable<string> Problems => new[] { lists.Problem, server.Problem, repository.Problem }.OfType<string>();

    // Reads the kept list or fetches it. An old list is better than none.
    internal async Task<ThumbnailIndex?> Index(string collection, CancellationToken stop)
    {
        var file = Path.Combine(cache, "libretro", collection + ".txt");
        var kept = ThumbnailIndex.FromFile(file);
        var now = clock.GetUtcNow();
        if (kept != null && kept.Fetched <= now && now - kept.Fetched < IndexAge) return kept;
        var answer = await lists.Get(new($"{Trees(collection)}:{Boxarts}"), stop).ConfigureAwait(false);
        if (answer.Result == WebResult.NotFound) return kept ?? (await Without(collection, stop).ConfigureAwait(false) ? new([], false, now) : null);
        if (answer.Result != WebResult.Found) return kept;
        if (ThumbnailIndex.FromGitHub(answer.Body, now) is not { } fresh)
        {
            lists.Fail("sent no list");
            return kept;
        }
        lists.Works();
        try { CacheFile.Write(file, fresh.ToFile()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Then it is fetched again next time.
        return fresh;
    }

    // A part of the collection without boxarts. That is an answer, and not worth a file. But one 404 is not enough for it:
    // all games of the console would count as not found. The repository says which folders it has.
    private async Task<bool> Without(string collection, CancellationToken stop)
    {
        var answer = await lists.Get(new(Trees(collection)), stop).ConfigureAwait(false);
        if (answer.Result == WebResult.NotFound) return true;
        if (answer.Result != WebResult.Found) return false;
        if (ThumbnailIndex.HasFolder(answer.Body, Boxarts) == false)
        {
            lists.Works();
            return true;
        }
        lists.Fail("does not have its list");
        return false;
    }

    private const string Boxarts = "Named_Boxarts";
    private static string Trees(string collection) => $"https://api.github.com/repos/libretro-thumbnails/{Repository(collection)}/git/trees/HEAD";

    internal static string Repository(string collection) => collection.Replace(' ', '_');

    // The names its other pictures have too, best first. Null while a list is missing.
    internal static PictureNames? Names(string asked, string[] names, IReadOnlyList<(string Collection, ThumbnailIndex? Index)> lists, string[] regions)
    {
        foreach (var (collection, index) in lists)
        {
            if (index == null) return null;
            if (index.Find(names, regions) is { Length: > 0 } found) return new(asked, collection, [.. found.Take(Tries).Select(entry => entry.Name)]);
        }
        return new(asked, "", []);
    }

    // One game. NotFound only if every list was there and complete. Instead: the checksum of a wrong cover that gives way. Keep: as for CoverFolder.Save.
    // Found hears the checksum of a cover that was really saved, and what it shows.
    internal async Task<LookupState> Find(string id, string[] names, IReadOnlyList<(string Collection, ThumbnailIndex? Index)> lists,
        string[] regions, string? instead, bool keep, Action<string, PictureOrigin> found, CancellationToken stop)
    {
        bool sure = true;
        foreach (var (collection, index) in lists)
        {
            sure &= index is { Partial: false };
            bool tried = false;
            foreach (var entry in index?.Find(names, regions).Take(Tries) ?? [])
            {
                var (state, picture) = await Picture(collection, entry, stop).ConfigureAwait(false);
                if (state == LookupState.Done && covers.Save(id, picture, instead, keep)) found(CoverFolder.Mark(picture), PictureOrigin.Of(collection, entry.Name));
                if (state != LookupState.NotFound) return state;
                tried = true;
            }
            // Three games in a row are no accident: then the repository is out of order, and the rest is asked later.
            if (tried) repository.Fail("does not have its pictures");
        }
        return sure ? LookupState.NotFound : LookupState.Later;
    }

    private async Task<(LookupState, byte[])> Picture(string collection, ThumbnailIndex.Entry entry, CancellationToken stop)
    {
        // The list says that the picture exists. A server that does not have it is out of order, and the next one decides.
        var answer = await server.Get(Address("https://thumbnails.libretro.com/", collection, entry.Name), stop).ConfigureAwait(false);
        if (answer.Result == WebResult.Found && Covers.Picture.Check(answer.Body) == PictureState.Fine)
        {
            server.Works();
            return (LookupState.Done, answer.Body);
        }
        if (answer.Result != WebResult.Later) server.Fail("does not have its pictures");

        var name = entry.Name;
        for (int i = 0; i <= Links; i++)
        {
            answer = await repository.Get(Address("https://raw.githubusercontent.com/libretro-thumbnails/", Repository(collection) + "/HEAD", name), stop).ConfigureAwait(false);
            if (answer.Result == WebResult.Later) return (LookupState.Later, []);
            if (answer.Result != WebResult.Found) break;
            var state = Covers.Picture.Check(answer.Body);
            if (state != PictureState.Bad)
            {
                // Half a picture is a broken download, not an answer.
                if (state == PictureState.Cut) repository.Fail("sent half a picture");
                else repository.Works();
                return (state == PictureState.Fine ? LookupState.Done : LookupState.Later, answer.Body);
            }
            if (Target(answer.Body) is not { } target) break;
            name = target;
        }
        return (LookupState.NotFound, []);
    }

    internal static string? Target(byte[] body)
    {
        if (body.Length > 300) return null;
        var name = Encoding.UTF8.GetString(body).Trim();
        return name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && ThumbnailIndex.IsPlain(name) ? name[..^4] : null;
    }

    private static Uri Address(string start, string folder, string name) =>
        new(start + string.Join('/', folder.Split('/').Select(Uri.EscapeDataString)) + "/Named_Boxarts/" + Uri.EscapeDataString(name) + ".png");
}
