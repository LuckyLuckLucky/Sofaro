using System.Collections.Concurrent;
using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// The achievements of all games. It lies over the play time. Every game is looked at on a worker, one after the other, and what is known comes in while the
// page is open. Nobody is asked: what the services said before is kept on this PC.
internal sealed class AllAchievementsPage(Desk desk) : IScreen
{
    private const int FreshMs = 400; // So often the rows are made anew while games come in.
    private AllAchievementsMenu? menu;
    private Run? run;
    private long last;

    private sealed class Run
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly ConcurrentQueue<GameEarned> Found = new();
        internal readonly List<GameEarned> All = [];
        internal int Of, Looked, Shown = -1;
        internal Task Work = Task.CompletedTask;
    }

    public string Trace => $"PlayTime,Achievements/{menu!.View.Group}/{menu.View.Selected}/{run?.Looked} of {run?.Of}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;

    // The game of the row stands beside it, in its case.
    public StageItem? Subject
    {
        get
        {
            var id = menu?.Chosen;
            if (id != shown.Id) shown = (id, id == null || desk.List.GameOf(id) is not { } game ? null : StageItem.Case(Consoles.CaseOf(game), game));
            return shown.Item;
        }
    }
    private (string? Id, StageItem? Item) shown; // Looked for among all games, so once for each row.

    internal void Enter()
    {
        menu = new(desk.Settings, DateTimeOffset.Now, TimeZoneInfo.Local);
        var next = run = new();
        var look = desk.Games.AchievementsKept();
        var games = desk.Games.WithAchievements(desk.Sessions);
        next.Of = games.Length;
        next.Work = AchievementWork.Quiet(Task.Run(async () =>
        {
            foreach (var game in games)
            {
                next.Stop.Token.ThrowIfCancellationRequested();
                if (await look(game.Id, next.Stop.Token).ConfigureAwait(false) is { } all) next.Found.Enqueue(new(game.Id, game.Title ?? game.Id, game.Console ?? "", all));
                Interlocked.Increment(ref next.Looked);
            }
        }, next.Stop.Token));
        last = 0;
        desk.Layer = this;
        desk.Release();
    }

    public void Close()
    {
        run?.Stop.Cancel();
        (menu, run) = (null, null);
    }

    public void Tick()
    {
        if (run is not { } now) return;
        // A game was found that runs already.
        if (desk.Flow.State != LaunchState.Browsing)
        {
            now.Stop.Cancel();
            return;
        }
        long time = System.Environment.TickCount64;
        int looked = now.Work.IsCompleted ? now.Of : Volatile.Read(ref now.Looked);
        if (looked == now.Shown || !now.Work.IsCompleted && time - last < FreshMs) return;
        (last, now.Shown) = (time, looked);
        while (now.Found.TryDequeue(out var one)) now.All.Add(one);
        menu!.Take(now.All, looked, now.Of);
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Change != 0) menu!.Section(command.Change);
        else if (command.Accept && menu!.Chosen is { } game)
        {
            // Among all games: the one behind the page can stand in a list that does not hold it.
            if (!desk.List.Open(new("home", "all", GameLists.All, game, 0))) desk.Felt(Feel.Refused);
            else desk.OpenDetails(at);
        }
        else if (command.Back)
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
