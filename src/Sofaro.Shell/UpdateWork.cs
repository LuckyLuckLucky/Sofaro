using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// Whether the game whose page is open has a newer version. Looked up when the player stays on it, never beside a game. Used only on the main thread.
internal sealed class UpdateWork(Desk desk)
{
    // Someone who goes through the pages of many games asks nobody about each of them.
    private const int CalmMs = 700;
    private string? game;
    private bool asked, told; // Told: the list on home knows it too.
    private Task<GameUpdate?>? work;
    private CancellationTokenSource stop = new();

    // Called in every frame while the page of this game is on the screen.
    internal GameUpdate? Of(string id)
    {
        bool ask = desk.Settings.LookUpGames;
        if (desk.Flow.State != LaunchState.Browsing)
        {
            Leave();
            return null;
        }
        if (game != id || asked != ask)
        {
            Leave();
            (game, asked, told) = (id, ask, false);
            var token = stop.Token;
            work = Look();
            async Task<GameUpdate?> Look()
            {
                await Task.Delay(CalmMs, token).ConfigureAwait(false);
                return await desk.Games.Update(id, ask, token).ConfigureAwait(false);
            }
        }
        if (work is { IsFaulted: true })
        {
            GD.PushError($"Updates: {work.Exception!.InnerException!.GetType().Name}");
            work = Task.FromResult<GameUpdate?>(null);
        }
        if (work is not { IsCompletedSuccessfully: true } done) return null;
        if (!told && ask) desk.Games.LearnUpdate(id, done.Result);
        told = true;
        return done.Result;
    }

    // Not this one any more. The next one is told of again.
    internal void Refuse(string id, GameUpdate update)
    {
        _ = AchievementWork.Quiet(desk.Games.RefuseUpdate(id, update.Date));
        if (game == id) work = Task.FromResult<GameUpdate?>(null);
        desk.Games.LearnUpdate(id, null);
    }

    internal void Leave()
    {
        if (game == null) return;
        stop.Cancel();
        stop = new();
        (game, work) = (null, null);
    }
}
