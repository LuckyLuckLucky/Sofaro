using Godot;

namespace Sofaro.Shell;

// The small pictures of a list, read one after the other and only near what is on the screen. Used only on the main thread.
// Side: how large they are kept.
internal sealed class AchievementIcons(int side = 128)
{
    private const int Most = 32, LargestFile = 8 * 1024 * 1024;
    private readonly Dictionary<string, ImageTexture?> made = new(StringComparer.OrdinalIgnoreCase); // Null: it cannot be used.
    private string[] wanted = [];
    private (string File, Task<Image?> Image)? reading;
    private Task leaving = Task.CompletedTask; // Pictures nobody will see.

    internal Texture2D? Of(string? file) => file == null ? null : made.GetValueOrDefault(file);

    // What is on the screen now, and what stands right beside it.
    internal void Want(IEnumerable<string?> files) => wanted = [.. files.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(Most)];

    // True when there is a new one to draw.
    internal bool Tick()
    {
        bool news = false;
        if (reading is { Image.IsCompleted: true } done)
        {
            reading = null;
            using var image = done.Image.IsCompletedSuccessfully ? done.Image.Result : null;
            made[done.File] = image == null ? null : ImageTexture.CreateFromImage(image);
            news = image != null;
        }
        if (made.Count > Most)
            foreach (var file in made.Keys.Except(wanted, StringComparer.OrdinalIgnoreCase).ToArray())
            {
                made.Remove(file, out var old);
                old?.Dispose();
            }
        if (reading == null && wanted.FirstOrDefault(file => !made.ContainsKey(file)) is { } next) reading = (next, Task.Run(() => Read(next, side)));
        return news;
    }

    private static Image? Read(string file, int side)
    {
        try
        {
            if (new FileInfo(file).Length > LargestFile) return null;
            var data = File.ReadAllBytes(file);
            bool png = data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4e, 0x47]);
            CoverWorker.CheckSize(data, png);
            var image = new Image();
            if ((png ? image.LoadPngFromBuffer(data) : image.LoadJpgFromBuffer(data)) != Error.Ok || image.IsEmpty())
            {
                image.Dispose();
                return null;
            }
            float scale = (float)side / Math.Max(image.GetWidth(), image.GetHeight());
            if (scale < 1) image.Resize(Math.Max(1, (int)(image.GetWidth() * scale)), Math.Max(1, (int)(image.GetHeight() * scale)), Image.Interpolation.Lanczos);
            return image;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    // The list is left. Nothing of it stays in memory.
    internal void Free()
    {
        foreach (var texture in made.Values) texture?.Dispose();
        made.Clear();
        wanted = [];
        if (reading is { } late) leaving = Task.WhenAll(leaving, late.Image.ContinueWith(done => { if (done.IsCompletedSuccessfully) done.Result?.Dispose(); }, TaskScheduler.Default));
        reading = null;
    }

    // At the end of Sofaro no worker may touch Godot any more.
    internal void End()
    {
        Free();
        leaving.Wait(TimeSpan.FromSeconds(1));
    }
}
