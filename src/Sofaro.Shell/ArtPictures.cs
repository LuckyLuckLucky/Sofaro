using Godot;

namespace Sofaro.Shell;

// The large picture of the selected game, read and made smaller on a worker, one at a time. A new one is only looked for when the player rests on a game.
// Soft: smaller copies of it are made too, so that it can be shown out of focus. A picture that is too small for the page is none then.
internal sealed class ArtPictures(string profile, bool soft = false) : IDisposable
{
    private const int Rests = 90;
    private const long Largest = 40 * 1024 * 1024;

    internal sealed record Shown((string Game, string? Art) Of, ImageTexture? Texture, bool Full);

    private (string Game, string? Art)? wanted; // The picture of Steam can come while the player already looks at the cover.
    private long since;
    private CancellationTokenSource? stop;
    private ((string Game, string? Art) Of, Task<(Image Picture, bool Full)?> Work)? worker;

    // The last one that is ready. It stays until the next one is, so the screen is never empty in between.
    internal Shown? Ready { get; private set; }

    // Once per frame while the page is open. Art: a file of Playnite. Parts: the ids whose cover stands in when there is no picture.
    internal bool Tick(string game, string? art, string[] parts, Vector2I room, long now)
    {
        var next = (game, art);
        if (next != wanted) (wanted, since) = (next, now);
        bool news = false;
        if (worker is { Work.IsCompleted: true } done)
        {
            worker = null;
            var found = done.Work.IsCompletedSuccessfully ? done.Work.Result : null;
            if (done.Of == wanted)
            {
                Ready = new(done.Of, found is { } fine ? ImageTexture.CreateFromImage(fine.Picture) : null, found?.Full == true);
                news = true;
            }
            found?.Picture.Dispose();
        }
        if (worker == null && Ready?.Of != wanted && now - since >= Rests)
        {
            var token = (stop ??= new()).Token;
            worker = (next, Task.Run(() => Load(art, parts, room, token)));
        }
        return news;
    }

    // Between the slow steps it looks whether the page is still open. What nobody will take is freed here.
    private (Image, bool)? Load(string? art, string[] parts, Vector2I room, CancellationToken token)
    {
        if (art != null && Read(art) is { } large)
        {
            if (token.IsCancellationRequested) return Free(large);
            bool full = large.GetWidth() >= Look.ArtLeast;
            // Never more points than the screen can show.
            float scale = full ? Math.Max((float)room.X / large.GetWidth(), (float)room.Y / large.GetHeight()) : 1;
            if (scale < 1) large.Resize(Math.Max(1, (int)MathF.Ceiling(large.GetWidth() * scale)), Math.Max(1, (int)MathF.Ceiling(large.GetHeight() * scale)), Image.Interpolation.Lanczos);
            if (soft && full) large.GenerateMipmaps();
            return token.IsCancellationRequested || soft && !full ? Free(large) : (large, full);
        }
        return token.IsCancellationRequested ? null : PictureScreen.CoverOf(profile, parts) is { } cover ? (cover, false) : null;

        static (Image, bool)? Free(Image image)
        {
            image.Dispose();
            return null;
        }
    }

    internal static Image? Read(string file)
    {
        try
        {
            if (new FileInfo(file) is not { Exists: true, Length: > 32 and <= Largest }) return null;
            var data = File.ReadAllBytes(file);
            bool png = data[0] == 0x89;
            if (!png && data[0] != 0xFF) return null;
            CoverWorker.CheckSize(data, png);
            var image = new Image();
            if ((png ? image.LoadPngFromBuffer(data) : image.LoadJpgFromBuffer(data)) == Error.Ok && !image.IsEmpty())
            {
                image.Convert(Image.Format.Rgb8);
                return image;
            }
            image.Dispose();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return null;
    }

    // The page is closed. Whoever showed the texture frees it.
    internal void Forget()
    {
        stop?.Cancel();
        // One that was ready in the same moment.
        worker?.Work.ContinueWith(done => done.Result?.Picture.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        (Ready, wanted, worker, stop) = (null, null, null, null);
    }

    public void Dispose()
    {
        var work = worker?.Work;
        Forget();
        try { work?.Wait(2000); }
        catch (AggregateException) { }
    }
}
