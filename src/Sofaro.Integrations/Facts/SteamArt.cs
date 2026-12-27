using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Facts;

// The large picture and the logo that Steam has for a game, by its number there. Only for the game somebody looks at, one after the other,
// and once: after that they lie in the profile and need no internet. Every method may be called from the main thread, nothing there waits.
public sealed class SteamArt : IDisposable
{
    private const int AgainDays = 30; // Steam can have got one meanwhile.
    private static readonly TimeSpan Rests = TimeSpan.FromMilliseconds(400), AfterTrouble = TimeSpan.FromMinutes(5);

    private sealed record Note(DateOnly Asked);
    // Done: Steam has answered, or there is nothing to ask. Failed: when it could not.
    private sealed record Known(string? Art, string? Logo, bool Done = false, long? Failed = null);

    private readonly SteamStore steam;
    private readonly TimeProvider clock;
    private readonly string folder;
    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<uint, Known> known = [];
    private (uint App, long Since) wanted;
    private (uint App, Task<bool> Work)? worker; // True: it got an answer.
    private volatile bool allowed; // The setting for the internet, also while a worker is on its way.

    public SteamArt(HttpClient http, TimeProvider clock, string profile)
    {
        (this.clock, folder) = (clock, Path.Combine(profile, "steam-art"));
        steam = new(http, clock, new("english", "US"));
    }

    // The files that are there, from the first call on. What is missing is loaded beside the screen when online says so, and the next calls find it.
    public (string? Art, string? Logo) Of(uint app, bool online)
    {
        allowed = online;
        if (worker is { Work.IsCompleted: true } done)
        {
            worker = null;
            bool answered = done.Work.IsCompletedSuccessfully && done.Work.Result;
            // Trouble is no answer. The network can come up later than Sofaro, after a start or a sleep.
            known[done.App] = Files(done.App) with { Done = answered, Failed = answered ? null : clock.GetTimestamp() };
        }
        if (wanted.App != app) wanted = (app, clock.GetTimestamp());
        // Two looks at the disk, once for each game. On a worker they would wait behind a slow answer for another game.
        if (!known.TryGetValue(app, out var now)) known[app] = now = Files(app);
        // The internet is asked only when the player rests on the game.
        if (worker == null && !stop.IsCancellationRequested && online && !now.Done && clock.GetElapsedTime(wanted.Since) >= Rests &&
            (now.Failed is not { } failed || clock.GetElapsedTime(failed) >= AfterTrouble))
            worker = (app, Task.Run(() => Look(app, now, stop.Token)));
        return (now.Art, now.Logo);
    }

    // Steam has said all it has about this game, so somebody else can be asked for the rest.
    public bool Settled(uint app) => known.TryGetValue(app, out var now) && now.Done;

    private string File(uint app, string kind) => Path.Combine(folder, $"{app}.{kind}");

    private Known Files(uint app)
    {
        string art = File(app, "jpg"), logo = File(app, "png");
        var there = new Known(System.IO.File.Exists(art) ? art : null, System.IO.File.Exists(logo) ? logo : null);
        return there with { Done = there is { Art: not null, Logo: not null } };
    }

    private async Task<bool> Look(uint app, Known there, CancellationToken stop)
    {
        try
        {
            var note = File(app, "json");
            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            if (CacheFile.Read<Note>(note) is { } last && Math.Abs(today.DayNumber - last.Asked.DayNumber) < AgainDays) return true;

            bool whole = true;
            if (there.Art == null)
            {
                var item = await steam.Get(app, stop).ConfigureAwait(false);
                if (item.Result == WebResult.Later) return false;
                if (item.Value?.Hero is { } hero) whole &= await Take([hero], File(app, "jpg"), png: false).ConfigureAwait(false);
            }
            // These two have a fixed address. Not every game has both, and some have none.
            if (there.Logo == null) whole &= await Take([.. new[] { "logo_2x.png", "logo.png" }.Select(name => new Uri($"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{app}/{name}"))], File(app, "png"), png: true).ConfigureAwait(false);
            if (whole) CacheFile.Write(note, new Note(today));
            return whole;
        }
        // A full disk or a file that is held. The game keeps its title and its cover.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }

        // False: nobody knows yet, because of trouble on the way.
        async Task<bool> Take(Uri[] addresses, string file, bool png)
        {
            foreach (var address in addresses)
            {
                if (!allowed) return false; // Switched off meanwhile.
                var answer = await steam.Picture(address, stop).ConfigureAwait(false);
                if (answer.Result == WebResult.Later) return false;
                if (answer.Result != WebResult.Found || Covers.Picture.IsPng(answer.Body) != png) continue;
                Directory.CreateDirectory(folder);
                CacheFile.Write(file, answer.Body);
                return true;
            }
            return true;
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try { worker?.Work.Wait(2000); }
        catch (AggregateException) { }
    }
}
