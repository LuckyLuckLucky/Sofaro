using Sofaro.Core;
using Sofaro.Integrations.Achievements;

namespace Sofaro.Shell;

// The achievements of the running game, over its menu. Only what lies on this PC is read, once each time the menu opens: no service is asked
// while a game runs. Only the small pictures are loaded, and only while the list is open. It has buttons of its own, because the pages have none then.
internal sealed class AchievementsOver(Desk desk, AchievementWork work, AchievementScreen paint)
{
    private const int RepeatMs = 100;
    private readonly PressGate gate = new();
    private (string Title, AchievementLook Look, CancellationTokenSource Stop)? look;
    private AchievementMenu? menu;
    private CancellationTokenSource? loading;
    private Commands repeating;
    private long repeatAt;

    internal bool IsOpen => menu != null;
    internal string Trace => $"Quick,{menu!.Trace}";
    internal (HintKey Key, string Label)[]? Hints => menu?.View.Hints;

    // Beside the row. Null without a game.
    internal string? Says => look is not { } now ? null : !now.Look.Looked ? "Looking…" : now.Look.Now?.Row ?? "None known";

    // The menu over the game has opened.
    internal void Begin(string game, string title)
    {
        End();
        CancellationTokenSource stop = new();
        var one = desk.Games.Achievements(game, count: false);
        look = (title, one, stop);
        _ = AchievementWork.Quiet(one.Ask(mayAsk: false, stop.Token)); // The list that is kept, too.
    }

    // Back in the game, or it is over.
    internal void End()
    {
        look?.Stop.Cancel();
        look = null;
        Close();
    }

    // False: there is nothing to show.
    internal bool Enter()
    {
        if (look is not { } now || now.Look.Now is not { Opens: true } known) return false;
        menu = new(now.Title, known, DateTimeOffset.Now, TimeZoneInfo.Local);
        gate.Reset();
        repeating = default;
        loading = CancellationTokenSource.CreateLinkedTokenSource(now.Stop.Token);
        now.Look.Want([.. menu.View.Rows.Take(12).Select(row => row.Of.Id)]);
        _ = AchievementWork.Quiet(now.Look.LoadPictures(work.MayAsk, loading.Token, work.MayLook));
        return true;
    }

    // A controller came back. What it brings along counts only after a full release.
    internal void Interrupt()
    {
        gate.Reset();
        repeating = default;
    }

    private void Close()
    {
        if (menu == null) return;
        loading?.Cancel();
        (menu, loading) = (null, null);
        paint.Show(null, _ => null, 0);
    }

    // Every frame while it is open. Active: Sofaro is in front.
    internal void Tick(long now, bool active, Buttons held)
    {
        var command = held.On(AppScreen.Details);
        bool pressed = gate.Press(active, held.Released);
        if (!active || !command.Repeats || command != repeating) repeating = default;
        if (pressed || repeating != default && now >= repeatAt)
        {
            repeatAt = now + (pressed ? desk.Settings.RepeatDelayMs : RepeatMs);
            if (command.Repeats) repeating = command;
            var before = menu!.Trace;
            if (command.Back)
            {
                desk.Felt(Feel.Back);
                Close();
                return;
            }
            if (command.Direction != 0) menu.Move(command.Direction);
            else if (command.Page != 0) menu.Section(command.Page);
            else if (command.Accept) menu.Accept();
            if (command.Direction != 0 || command.Page != 0 || command.Accept) desk.Felt(command.Accept ? Feel.Accept : before == menu.Trace ? Feel.Refused : Feel.Move);
        }
        if (paint.Near is { Length: > 0 } near) look?.Look.Want(near);
        paint.Show(menu!.View, one => look?.Look.Picture(one), look?.Look.Arrived ?? 0);
    }
}
