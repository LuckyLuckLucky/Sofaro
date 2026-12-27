using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Emulation;

namespace Sofaro.Shell;

// Stores the files of a game smaller, beside everything else and never beside a game. Used only on the main thread.
internal sealed class SmallerWork(Desk desk) : IDisposable
{
    private readonly SmallerRow row = new();
    private readonly UnpackWork unpack = new(desk); // The same place in the options: a game in an archive nobody can open is not made smaller.
    private (string Game, object Library)? looked;
    private Task<(CompressPlan? Plan, SmallerOffer? Offer)>? looking;
    private (string Game, Task<CompressResult> Task)? running;
    private CancellationTokenSource stop = new();
    private volatile string? doing;

    // Called in every frame while the options of this game are open.
    internal OwnRow? Of(string game)
    {
        if (unpack.Of(game) is { } packed) return packed;
        if (looked is not { } known || known.Game != game || !ReferenceEquals(known.Library, desk.Games.View.Library))
        {
            if (looked?.Game != game) row.Leave();
            (looked, looking) = ((game, desk.Games.View.Library), desk.Games.Smaller(game));
        }
        return row.Of(game, Offer?.Offer);
    }

    private (CompressPlan? Plan, SmallerOffer? Offer)? Offer => looking is { IsCompletedSuccessfully: true } done ? done.Result : null;

    internal void Press(string game)
    {
        if (unpack.Of(game) != null)
        {
            unpack.Press(game);
            return;
        }
        if (row.Stop(game))
        {
            stop.Cancel();
            quiet = long.MaxValue; // The player does not want it now. After the next start it goes on.
            return;
        }
        if (desk.Flow.State != LaunchState.Browsing || Offer is not ({ } plan, { } offer) || !row.Press(game, offer)) return;
        Start(game, plan);
    }

    private void Start(string game, CompressPlan plan)
    {
        stop = new();
        var token = stop.Token;
        doing = null;
        running = (game, desk.Games.MakeSmaller(game, plan, () => token.IsCancellationRequested, (stage, part) => doing = stage switch
        {
            CompressStage.Making => part > 0 ? Say.It($"Making it, {part:P0}") : Say.It("Making it…"),
            CompressStage.Checking => Say.It("Comparing…"),
            _ => Say.It("Nearly done…")
        }, token));
    }

    internal void Leave()
    {
        row.Leave();
        unpack.Leave();
    }

    // By itself, when the player has switched it on: one game after the other, and never in the first minute of a visit. When there is none, the next look comes
    // with the next change of the library.
    private const int CalmMs = 60_000, LaterMs = 300_000;
    private Task<(string Id, CompressPlan Plan)?>? next;
    private object? empty;
    private long quiet = System.Environment.TickCount64 + CalmMs;

    private void ByItself()
    {
        long now = System.Environment.TickCount64;
        if (desk.Flow.State != LaunchState.Browsing)
        {
            if (quiet != long.MaxValue) quiet = now + CalmMs;
            return;
        }
        if (next is { IsCompleted: true } found)
        {
            next = null;
            if (found is { IsCompletedSuccessfully: true, Result: { } game })
            {
                if (desk.Settings.ConvertGames && running == null && row.Begin(game.Id)) Start(game.Id, game.Plan);
            }
            else if (found.IsCompletedSuccessfully) empty = searched;
            else
            {
                if (found.Exception is { } error) GD.PushError($"Games to convert: {error.InnerException!.GetType().Name}");
                quiet = now + LaterMs;
            }
        }
        if (!desk.Settings.ConvertGames || running != null || next != null || now < quiet || desk.Probe && !desk.Games.OnTrialDrive || desk.Games.Searching || !desk.Games.UpToDate || ReferenceEquals(empty, desk.Games.View.Library)) return;
        searched = desk.Games.View.Library;
        next = desk.Games.NextToConvert(CancellationToken.None);
    }
    private object? searched; // The library that is being looked through.

    // Every frame, on every page. A game that starts is more important.
    internal void Tick()
    {
        unpack.Tick();
        desk.Unpacking = desk.List.Count > 0 ? unpack.Now(desk.List.Current.Id) : null;
        ByItself();
        if (running is not { } work) return;
        if (desk.Flow.State != LaunchState.Browsing) stop.Cancel();
        if (doing is { } text) row.Doing(text);
        if (!work.Task.IsCompleted) return;
        running = null;
        // A full drive or an open emulator is no better a second later.
        if (quiet != long.MaxValue && (!work.Task.IsCompletedSuccessfully || work.Task.Result.Later)) quiet = System.Environment.TickCount64 + LaterMs;
        if (work.Task.IsCompletedSuccessfully && work.Task.Result is var result)
            if (result.Note is { } note) row.End(null, note.Before, note.After, note.Originals);
            else row.End(result.Problem);
        else
        {
            GD.PushError($"Storing a game smaller: {work.Task.Exception?.InnerException?.GetType().Name}");
            row.End(Say.It("It did not work. Nothing was changed."));
        }
        looked = null;
    }

    // Its program ends at once, and the next start clears away what it had made.
    public void Dispose()
    {
        unpack.Dispose();
        stop.Cancel();
        try { running?.Task.Wait(TimeSpan.FromSeconds(6)); }
        catch (AggregateException) { }
    }
}
