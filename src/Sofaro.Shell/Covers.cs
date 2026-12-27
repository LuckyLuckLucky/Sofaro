using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// From: the id its file has, that of the game or of one that was joined into it.
internal sealed record Cover(Texture2D Texture, CoverPalette Palette, bool Placeholder, string From = "");

// The main thread owns the cache and pending stack. Only one decode can be in flight.
internal sealed class Covers : IDisposable
{
    private readonly string profile;
    private readonly Func<string, string[]> parts;
    private readonly HashSet<string> logged = [];
    // Only the single decode worker accesses this per-session set.
    private readonly HashSet<string> missing = [];
    private readonly long placeholderBytes;

    private void LogOnce(string line)
    {
        if (logged.Add(line)) GD.Print(line);
    }
    // Drawing all variants took 40 ms of every start. Most starts show only a few.
    private readonly Cover?[] placeholders = new Cover?[Look.ArtVariants];

    private Cover Placeholder(int index)
    {
        if (placeholders[index] is { } made) return made;
        var palette = Look.ArtPalette(index);
        return placeholders[index] = new(Look.Art(index, palette), palette, true);
    }

    private readonly CoverCache<Cover> cache;
    private Task<(Image Image, CoverPalette Palette, string From)?>? worker;

    // Parts names a game and all that were joined into it, in the order in which their covers count. Asked on the main thread, once for each cover that is read.
    internal Covers(string profile, Func<string, string[]> parts)
    {
        this.profile = profile;
        this.parts = parts;
        // Reserve every variant up front, so the budget does not depend on which ones were drawn.
        placeholderBytes = Look.ArtVariants * Look.ArtWidth * Look.ArtHeight * 4L;
        cache = new(id => Placeholder(Look.ArtIndex(id)), cover => cover.Texture.Dispose(), Look.CoverBudget - placeholderBytes);
    }

    internal long PlaceholderBytes => placeholderBytes;
    internal long Bytes => cache.Bytes + placeholderBytes;
    internal void PlanShelf(int index, int count, Func<int, string> id) => cache.PlanShelf(index, count, id);

    internal void Pause(string? selected) => cache.Pause(selected);

    public Cover Load(string id) => cache.Load(id);
    internal void Forget(string id) => cache.Forget(id);
    internal void Renew() => cache.Renew((id, cover) => Array.IndexOf(parts(id), cover.From) switch { < 0 => false, 0 or 1 => true, _ => null });
    public void Keep(HashSet<string> window, HashSet<string>? pinned = null) => cache.Keep(window, pinned);

    public string? Poll()
    {
        if (worker is { IsCompleted: false }) return null;
        var result = CoverWorker.Take(ref worker, LogOnce);
        using var image = result?.Image;
        long size = image?.GetDataSize() ?? 0;
        var finished = cache.Finish(size);
        string? changed = null;
        // Taken apart while it was read: Renew has already asked again.
        if (finished != null && image != null && parts(finished).Contains(result!.Value.From))
        {
            cache.Replace(finished, new(ImageTexture.CreateFromImage(image), result.Value.Palette, false, result.Value.From), size);
            changed = finished;
        }
        if (cache.Start() is string id)
        {
            var ids = parts(id);
            worker = Task.Run(() => Decode(id, ids));
        }
        return changed;
    }

    private (Image, CoverPalette, string)? Decode(string title, string[] ids)
    {
        Exception? failure = null;
        foreach (var (from, path) in CoverWorker.Files(profile, ids))
        {
            var (name, extension) = (Path.GetFileName(path), Path.GetExtension(path));
            Image? image = null;
            try
            {
                using var input = File.OpenRead(path);
                if (input.Length > 32 * 1024 * 1024) throw new InvalidDataException("file too large");
                var data = new byte[input.Length];
                input.ReadExactly(data);
                CoverWorker.CheckSize(data, extension == ".png");
                image = new Image();
                var error = extension == ".png" ? image.LoadPngFromBuffer(data) : image.LoadJpgFromBuffer(data);
                if (error == Error.Ok && !image.IsEmpty())
                {
                    var (width, height) = Look.CoverSize(image.GetWidth(), image.GetHeight());
                    if (height < image.GetHeight()) image.Resize(width, height, Image.Interpolation.Lanczos);
                    image.Convert(Image.Format.Rgba8);
                    using var sample = image.Duplicate() as Image;
                    sample!.Resize(64, 64);
                    var palette = CoverPalette.FromRgba(sample.GetData());
                    image.GenerateMipmaps();
                    var decoded = image;
                    image = null; // Transfer ownership to the main thread.
                    return (decoded, palette, from);
                }
                failure = new InvalidDataException($"{name}: {(error == Error.Ok ? "empty image" : error.ToString())}");
            }
            catch (Exception error)
            {
                failure = new InvalidDataException($"{name}: {error.Message}", error);
            }
            finally
            {
                image?.Dispose();
            }
        }
        if (failure != null) throw failure;
        if (missing.Add(title)) throw new FileNotFoundException($"Missing cover for {title}");
        return null;
    }

    public void Dispose()
    {
        Keep([]);
        foreach (var cover in placeholders) cover?.Texture.Dispose();
        CoverWorker.Take(ref worker, LogOnce)?.Image.Dispose();
    }
}
