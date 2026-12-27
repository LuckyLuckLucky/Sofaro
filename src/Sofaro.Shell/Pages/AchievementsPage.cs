using Sofaro.Core;
using Sofaro.Integrations.Achievements;

namespace Sofaro.Shell;

// The list of the achievements of one game. It lies over its details.
internal sealed class AchievementsPage(Desk desk, AchievementWork work, AchievementScreen paint) : IScreen
{
    private AchievementMenu? menu;
    private string game = "";
    private CancellationTokenSource stop = new(); // Pictures are only loaded while somebody looks at the list.
    private (AchievementLook Look, GameAchievements? All, Task Run)? loading;

    public string Trace => $"Details,{menu!.Trace}";
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public bool InRoom => true;

    internal void Enter()
    {
        if (desk.List.Count == 0 || work.Of(desk.List.Current.Id) is not { Opens: true } known) return;
        game = desk.List.Current.Id;
        menu = new(desk.List.Current.Title ?? game, known, DateTimeOffset.Now, TimeZoneInfo.Local);
        (stop, loading) = (new(), null);
        paint.InRoom = true;
        desk.Layer = this;
        desk.Release();
    }

    public void Close()
    {
        stop.Cancel();
        (menu, loading) = (null, null);
        paint.Show(null, _ => null, 0);
        paint.InRoom = false;
    }

    public bool Input(Commands command, long at)
    {
        if (command.Back)
        {
            desk.Lift();
            // What is still held does nothing on the details.
            desk.Release();
        }
        else if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Accept) menu!.Accept();
        return true;
    }

    public void Tick()
    {
        // A game was found that runs already, or the one of this list is gone.
        if (desk.Flow.State != LaunchState.Browsing || desk.List.Count == 0 || desk.List.Current.Id != game)
        {
            desk.Lift();
            return;
        }
        // Something newer replaces the list. An empty answer never takes away what the player reads.
        if (work.Of(game) is { Opens: true } known) menu!.Update(known);
        var look = work.Look;
        // Until the first picture of the list is drawn, its own order.
        look?.Want(paint.Near is { Length: > 0 } near ? near : [.. menu!.View.Rows.Take(12).Select(row => row.Of.Id)]);
        if (look != null && (loading == null || !ReferenceEquals(loading.Value.Look, look) || loading.Value.Run.IsCompleted && !ReferenceEquals(loading.Value.All, look.Now?.All)))
            loading = (look, look.Now?.All, AchievementWork.Quiet(look.LoadPictures(work.MayAsk, stop.Token, work.MayLook)));
        paint.Show(menu!.View, one => look?.Picture(one) ?? one.Icon, look?.Arrived ?? 0);
    }
}
