using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Emulation;

namespace Sofaro.Shell;

// Unpacks a game that lies in an archive, after two presses and never beside a game. Used only on the main thread.
internal sealed class UnpackWork(Desk desk) : IDisposable
{
    private readonly UnpackRow row = new();
    private (string Game, object Library)? looked;
    private Task<(UnpackPlan? Plan, UnpackOffer? Offer)>? looking;
    private Task<UnpackResult>? running;
    private CancellationTokenSource stop = new();
    private double part;

    private (UnpackPlan? Plan, UnpackOffer? Offer)? Offer => looking is { IsCompletedSuccessfully: true } done ? done.Result : null;

    // Called in every frame while the options of this game are open.
    internal OwnRow? Of(string game)
    {
        if (looked is not { } known || known.Game != game || !ReferenceEquals(known.Library, desk.Games.View.Library))
        {
            if (looked?.Game != game) row.Leave();
            (looked, looking) = ((game, desk.Games.View.Library), desk.Games.Packed(game));
        }
        return row.Of(game, Offer?.Offer);
    }

    internal void Press(string game)
    {
        if (row.Stop(game))
        {
            stop.Cancel();
            return;
        }
        if (desk.Flow.State != LaunchState.Browsing || Offer is not ({ } plan, { } offer) || !row.Press(game, offer)) return;
        stop = new();
        part = 0;
        running = desk.Games.Unpack(plan, made => Volatile.Write(ref part, made), stop.Token);
    }

    internal void Leave()
    {
        row.Leave();
        looked = null; // The player can delete the folder meanwhile.
    }

    internal StartProblem? Now(string game) => row.Now(game);

    // Every frame, on every page. A game that starts is more important.
    internal void Tick()
    {
        if (running is not { } work) return;
        if (desk.Flow.State != LaunchState.Browsing) stop.Cancel();
        row.Doing(Volatile.Read(ref part));
        if (!work.IsCompleted) return;
        running = null;
        if (work.IsFaulted) GD.PushError($"Unpacking a game: {work.Exception!.InnerException!.GetType().Name}");
        if (work.IsCompletedSuccessfully) row.End(work.Result.Problem, work.Result.Old);
        else row.End(Say.It("It did not work. Nothing was changed."));
        looked = null;
    }

    public void Dispose()
    {
        stop.Cancel();
        try { running?.Wait(TimeSpan.FromSeconds(6)); }
        catch (AggregateException) { }
    }
}
