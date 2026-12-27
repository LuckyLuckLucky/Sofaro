using System.Security.Cryptography;
using System.Text;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Facts;

// Large pictures and logos of SteamGridDB, for games that have none from Playnite or Steam. Like SteamArt: only for the game somebody looks at,
// one after the other and once, and after that they need no internet. Without a key of the player it only shows what was loaded before.
public sealed class GridArt : IDisposable
{
    private readonly GridClient client;
    private readonly CancellationTokenSource stop = new();
    private readonly Kind arts, logos;

    public GridArt(HttpClient http, TimeProvider clock, string profile, ISecretStore secrets)
    {
        client = new(http, clock, secrets);
        var folder = Path.Combine(profile, "grid-art");
        (arts, logos) = (new(client, clock, folder, false, stop.Token), new(client, clock, folder, true, stop.Token));
    }

    // Asked in every picture and never waits. What is missing is loaded beside the screen when online says so.
    public string? Art(string game, GridQuestion question, bool online) => arts.Of(game, question, online);
    public string? Logo(string game, GridQuestion question, bool online) => logos.Of(game, question, online);

    public void Dispose()
    {
        stop.Cancel();
        arts.Wait();
        logos.Wait();
    }

    private sealed class Kind(GridClient client, TimeProvider clock, string folder, bool logo, CancellationToken stop)
    {
        private const int AgainDays = 30;
        private static readonly TimeSpan Rests = TimeSpan.FromMilliseconds(400), AfterTrouble = TimeSpan.FromMinutes(5);
        private sealed record Note(DateOnly Asked, string Name);
        // Done: there was an answer. Failed: when there was none.
        private sealed record Known(string? File, bool Done, long? Failed = null);

        private readonly Dictionary<(string, GridQuestion), Known> known = [];
        private ((string Game, GridQuestion Question) Of, long Since) wanted;
        private ((string Game, GridQuestion Question) Of, Task<bool> Work)? worker;
        private volatile bool allowed;

        internal string? Of(string game, GridQuestion question, bool online)
        {
            allowed = online;
            var of = (game, question);
            if (worker is { Work.IsCompleted: true } done)
            {
                worker = null;
                bool answered = done.Work.IsCompletedSuccessfully && done.Work.Result;
                var file = There(done.Of.Game);
                known[done.Of] = new(file, answered || file != null, answered ? null : clock.GetTimestamp());
            }
            if (wanted.Of != of) wanted = (of, clock.GetTimestamp());
            if (!known.TryGetValue(of, out var now)) known[of] = now = There(game) is { } file ? new(file, true) : new(null, false);
            if (worker == null && !stop.IsCancellationRequested && online && !now.Done && clock.GetElapsedTime(wanted.Since) >= Rests &&
                (now.Failed is not { } failed || clock.GetElapsedTime(failed) >= AfterTrouble))
                worker = (of, Task.Run(() => Look(game, question)));
            return now.File;
        }

        // The id of a game can hold signs that no file may have.
        private string Path(string game, string end) => System.IO.Path.Combine(folder, $"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(game)))[..24]}.{(logo ? "logo" : "art")}.{end}");
        private string? There(string game) => Path(game, "picture") is var file && File.Exists(file) ? file : null;

        // True: there is nothing more to ask for now. Without a key too, but then nothing is remembered on the disk.
        private async Task<bool> Look(string game, GridQuestion question)
        {
            // Not Done: a key can be given while Sofaro runs. Until then nobody is asked.
            if (!client.HasKey) return false;
            try
            {
                var note = Path(game, "json");
                var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
                if (CacheFile.Read<Note>(note) is { } last && last.Name == question.Name && Math.Abs(today.DayNumber - last.Asked.DayNumber) < AgainDays) return true;
                var (result, address) = await client.Best(question, logo, stop).ConfigureAwait(false);
                if (result is WebResult.Later or WebResult.Denied || !allowed) return false;
                if (address != null)
                {
                    var picture = await client.Picture(address, stop).ConfigureAwait(false);
                    if (picture.Result == WebResult.Later) return false;
                    if (picture.Result == WebResult.Found && Usable(picture.Body)) CacheFile.Write(Path(game, "picture"), picture.Body);
                }
                CacheFile.Write(note, new Note(today, question.Name));
                return true;
            }
            // A full disk or a file that is held. The game keeps its title and its cover.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }

        private bool Usable(byte[] body) => body.Length > 32 && (Covers.Picture.IsPng(body) || !logo && body[0] == 0xFF && body[1] == 0xD8);

        internal void Wait()
        {
            try { worker?.Work.Wait(2000); }
            catch (AggregateException) { }
        }
    }
}
