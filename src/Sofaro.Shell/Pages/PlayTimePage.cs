using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Lumen;

namespace Sofaro.Shell;

// What was played, how long and when. The log is read and added up beside the screen each time it opens.
internal sealed class PlayTimePage(Desk desk, AllAchievementsPage achievements, SettingsPage settings) : IScreen
{
    private PlayTimeMenu? menu;
    private Task<PlayPeriod[]>? adding;

    public string Trace => $"PlayTime,{menu!.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public bool Wide => true; // For its bars.

    public void Open()
    {
        menu = new(desk.Settings);
        var (view, folder, profile) = (desk.Games.View, desk.Folder, desk.Games.Profiles.Active.Id);
        adding = Task.Run(() =>
        {
            PlaySpan[] sessions = [.. new SessionFiles(folder) { Profile = profile }.Spans().Select(session => session with { Game = view.Owner(session.Game) })];
            var now = DateTimeOffset.Now;
            var (old, undated) = PlayStats.Place(view.Old(OldSessions.Kept(folder)), view.Undated);
            sessions = [.. old, .. sessions];
            return Enum.GetValues<PlayRange>().Select(range => PlayStats.Of(range, sessions, now, TimeZoneInfo.Local, undated)).ToArray();
        });
    }

    public void Close() => (menu, adding) = (null, null);

    public void Tick()
    {
        menu!.Before = desk.Games.Saves && !desk.Games.View.Imported && desk.Games.HasPlaynite(desk.Playnite) == true;
        if (adding is not { IsCompleted: true } done) return;
        adding = null;
        if (done.IsCompletedSuccessfully) menu!.Take(done.Result, desk.Games.View.Title);
        else
        {
            menu!.Fail();
            GD.PushError($"Play time: {done.Exception!.InnerException}");
        }
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Change != 0) menu!.Section(command.Change);
        else if (command.Accept && menu!.OnBefore)
        {
            desk.Show(AppScreen.Settings);
            settings.ToImport();
        }
        else if (command.Accept) achievements.Enter();
        else if (command.Back) desk.CloseMenu();
        return true;
    }
}
