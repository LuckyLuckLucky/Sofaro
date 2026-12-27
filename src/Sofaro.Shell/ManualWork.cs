using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// Looks for the manual of the game whose options are open, and loads it. It ends with the page. Used only on the main thread.
internal sealed class ManualWork(Desk desk)
{
    private readonly ManualRow row = new();
    private string? game;
    private Task<(ManualOffer[] Offers, string? Problem)>? looking;
    private Task<(string? File, string? Problem)>? loading;
    private CancellationTokenSource stop = new();
    private double part;

    // Null: this profile or the settings do not allow it.
    internal (OwnRow Row, bool Less, bool More)? Of(string id)
    {
        if (!desk.Settings.LookUpGames || desk.Games.Profiles.Active.Limited || !OperatingSystem.IsWindows()) return null;
        if (game != id)
        {
            Leave();
            game = id;
        }
        return (row.Row, row.Less, row.More);
    }

    internal void Turn(int step) => row.Turn(step);

    internal void Press()
    {
        if (game is not { } id || desk.Flow.State != LaunchState.Browsing) return;
        var chosen = row.Chosen;
        var token = stop.Token;
        switch (row.Press())
        {
            case ManualOrder.Look: looking = desk.Games.FindManual(id, token); break;
            case ManualOrder.Load:
                part = 0;
                loading = desk.Games.LoadManual(id, chosen!, now => Volatile.Write(ref part, now), token);
                break;
        }
    }

    // The file, once, when it has come.
    internal string? Tick()
    {
        if (loading != null) row.Loading(Volatile.Read(ref part));
        if (looking is { IsCompleted: true } found)
        {
            looking = null;
            if (found.IsCompletedSuccessfully) row.Found(found.Result.Offers, found.Result.Problem);
            else
            {
                if (found.Exception is { } error) GD.PushError($"Manuals: {error.InnerException!.GetType().Name}");
                row.Found([], Say.It("Nobody answers right now. Try it again later."));
            }
        }
        if (loading is not { IsCompleted: true } done) return null;
        loading = null;
        if (!done.IsCompletedSuccessfully)
        {
            if (done.Exception is { } error) GD.PushError($"Loading a manual: {error.InnerException!.GetType().Name}");
            row.Loaded(Say.It("It could not be loaded. Try it again later."));
            return null;
        }
        row.Loaded(done.Result.Problem);
        return done.Result.File;
    }

    internal void Leave()
    {
        if (game == null) return;
        stop.Cancel();
        stop = new();
        (game, looking, loading) = (null, null, null);
        row.Leave();
    }
}
