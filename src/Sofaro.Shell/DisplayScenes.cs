using Godot;
using Sofaro.Integrations.Covers;

namespace Sofaro.Shell;

/// <summary>What a game shows on the display of a console: a scene, or its title screen. A cover belongs on a case, and it has the name of the
/// console on it. Used only on the main thread, one game after the other.</summary>
// Ask: the names of the pictures in the collection, and whether the internet may be asked.
internal sealed class DisplayScenes(string profile, Func<string, (PictureNames? Names, bool Online)> ask)
{
    private const int Most = 12;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5); // So long the display stays dark for a picture from the internet.
    private readonly Dictionary<string, (ImageTexture? Picture, long Used, (PictureNames? Names, bool Online) Asked)> there = new(StringComparer.Ordinal); // Null: there is none.
    private GamePictures? pictures;
    private (string Id, Task<Image?> Work, CancellationTokenSource Stop, long Since)? loading;
    private (PictureNames? Names, bool Online) asked; // With what the one that loads was asked for.
    private long clock;

    // Null: none yet, or there is none (Waits says which).
    internal Texture2D? Get(string id)
    {
        // A scene holds as long as the game is taken for the same one. "Nothing was found" holds only until the internet may be asked, too.
        if (there.TryGetValue(id, out var one) && ask(id) is var now && one.Asked.Names == now.Names && (one.Picture != null || one.Asked.Online == now.Online))
        {
            there[id] = one with { Used = ++clock };
            return one.Picture;
        }
        if (loading?.Id == id) return null;
        Drop();
        var (names, online) = ask(id);
        var from = pictures ??= new(Integrations.Trailers.SteamTrailer.CreateClient(), TimeProvider.System, profile);
        CancellationTokenSource stop = new();
        asked = (names, online);
        loading = (id, Task.Run(() => Load(from, id, names, online, stop.Token), stop.Token), stop, System.Environment.TickCount64);
        return null;
    }

    // It can still come, so nothing else is shown for a moment.
    internal bool Waits(string id) => loading is { } now && now.Id == id && System.Environment.TickCount64 - now.Since < Patience.TotalMilliseconds;

    // True: something is known now, or it takes too long.
    internal bool Poll()
    {
        if (loading is not { Work.IsCompleted: true } done) return false;
        loading = null;
        done.Stop.Dispose();
        // Without an answer it is asked again when the game comes back to the display.
        using var image = done.Work.IsCompletedSuccessfully ? done.Work.Result : null;
        if (there.TryGetValue(done.Id, out var before)) before.Picture?.Dispose(); // Only our hold on it. What still shows it keeps it.
        there[done.Id] = (image == null ? null : ImageTexture.CreateFromImage(image), ++clock, asked);
        foreach (var (old, one) in there.OrderByDescending(one => one.Value.Used).Skip(Most).ToArray())
        {
            one.Picture?.Dispose();
            there.Remove(old);
        }
        return true;
    }

    private static async Task<Image?> Load(GamePictures from, string id, PictureNames? names, bool online, CancellationToken stop)
    {
        try
        {
            // The scene is the last one. A title screen says the name again, and a scene shows the game.
            foreach (var data in (await from.Load(id, names, online, stop).ConfigureAwait(false)).Pictures.Reverse())
            {
                var image = new Image();
                try
                {
                    CoverWorker.CheckSize(data, png: true);
                    if (image.LoadPngFromBuffer(data) == Error.Ok && !image.IsEmpty())
                    {
                        image.GenerateMipmaps();
                        return image;
                    }
                }
                catch (InvalidDataException) { }
                image.Dispose();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private void Drop()
    {
        if (loading is not { } old) return;
        old.Stop.Cancel();
        old.Work.ContinueWith(done => { if (done.IsCompletedSuccessfully) done.Result?.Dispose(); }, TaskScheduler.Default);
        loading = null;
    }

    // A game starts, or Sofaro ends.
    internal void Rest()
    {
        Drop();
        foreach (var one in there.Values) one.Picture?.Dispose();
        there.Clear();
    }
}
