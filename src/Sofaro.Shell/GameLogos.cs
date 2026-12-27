using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// The logo of the selected game. Read and cut on a worker, one at a time, once the player rests on a game. Keeps only this one.
internal sealed class GameLogos : IDisposable
{
    private const int Largest = 8 * 1024 * 1024, Rests = 120, Waits = 250;
    private const int Wide = 1400, High = 400; // Twice the place on a screen of 1920 points.

    private string? wanted, known; // Known: the file that was looked at. It can have no logo that can be shown.
    private long since;
    private ImageTexture? picture;
    private (string File, Task<Image?> Work)? worker;
    private (string Game, long At, bool Decided, ImageTexture? Picture)? page;

    // Once per frame. Null while there is nothing to show, for example during a game: then nothing is kept either.
    internal void Tick(string? file, long now)
    {
        if (file != wanted) (wanted, since) = (file, now);
        if (worker is { Work.IsCompleted: true } done)
        {
            worker = null;
            var image = done.Work.IsCompletedSuccessfully ? done.Work.Result : null;
            // An answer for a game the player has left. The logo that is on the screen stays.
            if (done.File == wanted) Keep(done.File, image != null ? ImageTexture.CreateFromImage(image) : null);
            image?.Dispose();
        }
        if (wanted == null) Keep(null, null);
        else if (known != wanted && worker == null && now - since >= Rests) worker = (wanted, Task.Run(() => Load(wanted)));
    }

    // For the details. Waits: it is not known yet, and nothing should stand there that is replaced in the next moment.
    // What was shown first stays until the game is another one, so a title never turns into a logo under the eyes of the player.
    internal (Texture2D? Logo, bool Waits) For(string game, string? file, long now)
    {
        if (page?.Game != game) page = (game, now, file == null, null);
        var at = page!.Value;
        if (!at.Decided && known == file) page = at with { Decided = true, Picture = picture };
        else if (!at.Decided && now - at.At > Waits) page = at with { Decided = true };
        // It was freed with its game.
        if (page.Value.Picture is { } old && old != picture) page = page.Value with { Picture = null };
        return (page.Value.Picture, !page.Value.Decided);
    }

    // The details are closed. The next time it can be there from the start.
    internal void Left() => page = null;

    private void Keep(string? file, ImageTexture? next)
    {
        if (picture != next) picture?.Dispose();
        (known, picture) = (file, next);
    }

    private static Image? Load(string file)
    {
        try
        {
            if (new FileInfo(file) is not { Exists: true, Length: > 32 and <= Largest }) return null;
            var data = File.ReadAllBytes(file);
            if (data[0] != 0x89 || data[1] != (byte)'P') return null;
            CoverWorker.CheckSize(data, png: true);
            using var whole = new Image();
            if (whole.LoadPngFromBuffer(data) != Error.Ok || whole.IsEmpty()) return null;
            whole.Convert(Image.Format.Rgba8);
            if (LogoShape.Of(whole.GetData(), whole.GetWidth(), whole.GetHeight()) is not { } part) return null;
            var logo = whole.GetRegion(new(part.X, part.Y, part.Width, part.Height));
            float scale = Math.Min(1, Math.Min((float)Wide / part.Width, (float)High / part.Height));
            // Clear points often have a colour of their own, which would shine through at the edges.
            logo.FixAlphaEdges();
            if (scale < 1) logo.Resize(Math.Max(1, (int)(part.Width * scale)), Math.Max(1, (int)(part.Height * scale)), Image.Interpolation.Lanczos);
            return logo;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    public void Dispose()
    {
        try { worker?.Work.Wait(2000); }
        catch (AggregateException) { }
        Keep(null, null);
    }
}
