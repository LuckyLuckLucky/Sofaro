using System.Text;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Covers;

// What a picture shows: a collection, and the titles in it without versions and regions. A renaming that leads to the same game
// is no reason to load anything again.
internal sealed record PictureOrigin(string Collection, string[] Titles)
{
    internal static PictureOrigin Of(string collection, params string[] names) =>
        new(collection, [.. names.SelectMany(name => ThumbnailIndex.Keys(name).DefaultIfEmpty(name)).Distinct(StringComparer.Ordinal)]);

    internal bool Is(PictureOrigin other) => Collection == other.Collection && Titles.Intersect(other.Titles, StringComparer.Ordinal).Any();

    // A small file beside a picture.
    internal void Write(string path) => CacheFile.Write(path, Encoding.UTF8.GetBytes(string.Join('\n', Titles.Prepend(Collection))));

    // Null: nobody knows.
    internal static PictureOrigin? Read(string path)
    {
        try { return File.ReadAllLines(path) is [var collection, .. { Length: > 0 } titles] ? new(collection, titles) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}

// To which question the covers of libretro belong, so that a wrong one is noticed after a correction. It says nothing about
// covers of the player and of Playnite, and without it every cover stays as it is.
internal sealed class CoverOrigins
{
    private const int Version = 1;
    // Mark is the checksum of the cover. Another picture has no known origin.
    private sealed record Known(string Mark, string Asked, PictureOrigin From);
    private sealed record Content(int Version, Dictionary<string, Known?> Covers);

    private readonly string path;
    private readonly Lock sync = new();
    private readonly Dictionary<string, Known> covers = new(StringComparer.Ordinal);
    private bool changed;

    internal CoverOrigins(string path)
    {
        this.path = path;
        if (CacheFile.Read<Content>(path) is { Version: Version, Covers: { } known })
            foreach (var (id, one) in known)
                if (one is { Mark: not null, Asked: not null, From: { Collection: not null, Titles: not null } }) covers[id] = one;
    }

    internal void Set(string id, string mark, string asked, PictureOrigin from)
    {
        lock (sync)
        {
            covers[id] = new(mark, asked, from);
            changed = true;
        }
    }

    // The names of the pictures are about to change. For a cover nobody knows anything about, they still say where it came from.
    internal void Learn(string id, string mark, PictureNames before)
    {
        lock (sync) if (covers.GetValueOrDefault(id)?.Mark == mark) return;
        Set(id, mark, before.Asked, PictureOrigin.Of(before.Collection, before.Names));
    }

    // True only when it is known for sure that this cover belongs to another game than the names.
    internal bool Wrong(string id, string mark, PictureNames now)
    {
        lock (sync)
        {
            if (covers.GetValueOrDefault(id) is not { } known || known.Mark != mark || known.Asked == now.Asked) return false;
            if (!known.From.Is(PictureOrigin.Of(now.Collection, now.Names))) return true;
            covers[id] = known with { Asked = now.Asked };
            changed = true;
            return false;
        }
    }

    internal void Save()
    {
        lock (sync)
        {
            if (!changed) return;
            CacheFile.Write(path, new Content(Version, covers!));
            changed = false;
        }
    }
}
