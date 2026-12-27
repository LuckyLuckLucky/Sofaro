using Sofaro.Core;

namespace Sofaro.Shell;

// "Profiles" lies over the settings. Changed: another one plays now.
internal sealed class ProfilesPage(Desk desk, KeyPage keys, Action changed) : IScreen
{
    private ProfilesMenu? menu;
    private Task<(bool Right, string Id)>? checking;

    // A name says who plays here, so a trace holds only the row.
    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Selected + 1} of {menu.View.Lines.Length}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public StageItem? Subject => new(Sofaro.Integrations.Models.ModelKind.World, "controller", "", null);

    internal void Enter()
    {
        menu = new(desk.Settings, desk.Games.Profiles);
        desk.Layer = this;
        desk.Release();
    }

    public void Close() => (menu, checking) = (null, null);

    // The code is compared beside the screen, because that is slow on purpose.
    public void Tick()
    {
        if (checking is not { IsCompleted: true } done) return;
        checking = null;
        if (done.IsCompletedSuccessfully && done.Result.Right) Choose(done.Result.Id);
        else menu!.WrongCode();
    }

    private void Choose(string id)
    {
        if (!desk.Games.ChooseProfile(id))
        {
            menu!.Failed();
            return;
        }
        changed();
        // Where the other one begins: their games, and not the settings of somebody else.
        desk.CloseMenu(games: true);
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Change != 0) menu!.Change(command.Change);
        else if (command.Reset) menu!.Remove();
        else if (command.Accept) Do(menu!.Accept());
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }

    private void Do((ProfileOrder Order, string Id) what)
    {
        var (order, id) = what;
        var profiles = desk.Games.Profiles;
        switch (order)
        {
            case ProfileOrder.Switch: Choose(id); break;
            case ProfileOrder.Code:
                keys.Ask(Say.It("Code"), "", Profiles.LongestCode, Say.It("The code of the grown-up leads out of this profile."), text => checking = Task.Run(() => (profiles.Knows(text), id)), () => { },
                    Say.It("Go on"), Say.It("Stay in this profile?"), secret: true, hidden: true);
                break;
            case ProfileOrder.NewName:
                var fresh = Guid.NewGuid().ToString("N");
                keys.Ask(Say.It("New profile"), "", Profiles.LongestName, Say.It("The name of the one who plays."), text => { if (profiles.Add(text, fresh)) menu?.Update(fresh); else menu?.Failed(); }, () => { }, question: Say.It("Leave without saving?"));
                break;
            case ProfileOrder.Rename:
                keys.Ask(Say.It("Name"), profiles.All.First(one => one.Id == id).Name, Profiles.LongestName, Say.It("The name of the one who plays."), text => { if (profiles.Rename(id, text)) menu?.Update(); else menu?.Failed(); }, () => { }, question: Say.It("Leave without saving?"));
                break;
            case ProfileOrder.NewCode:
                keys.Ask(Say.It("Code"), "", Profiles.LongestCode, Say.It("Letters and numbers, at least four. Capitals do not count. Nobody should see it who should not know it."), text =>
                {
                    if (!Profiles.Fits(text)) menu?.BadCode();
                    else if (profiles.SetCode(text)) menu?.Update();
                    else menu?.Failed();
                }, () => { }, question: Say.It("Leave without saving?"), secret: true, hidden: true);
                break;
        }
    }
}
