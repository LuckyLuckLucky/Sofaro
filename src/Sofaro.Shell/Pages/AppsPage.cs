using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// Behind the world "Apps": one after the other, painted like the choice of a console.
internal sealed class AppsPage(Desk desk, WorldScreen paint, Func<WebApp, bool> start) : IScreen
{
    private readonly AppMenu menu = new(WebApps.All);
    private readonly AppHelp help = new(desk);
    private int direction = 1;

    public string Trace => $"Apps,{menu.Here.Name}";
    public bool Covers => true;
    public bool HasObject => true;
    public (HintKey Key, string Label)[]? Hints => hints;
    private static readonly (HintKey, string)[] hints = [(HintKey.Accept, "Open"), (HintKey.Back, "Main menu")];

    internal void Select(string gameId)
    {
        menu.Update(WebApps.There(desk.HasDiscord));
        menu.Select(gameId);
    }

    public void Open()
    {
        menu.Update(WebApps.There(desk.HasDiscord));
        direction = 1;
        Draw();
    }

    public void Close()
    {
        paint.Show(null);
        desk.Row.CloseStage();
    }

    public bool Input(Commands command, long at)
    {
        switch (menu.Press(command))
        {
            case AppOrder.Back: desk.Show(AppScreen.Worlds); break;
            case AppOrder.Start when !desk.Settings.AppsKnown: help.Enter(Go); break;
            case AppOrder.Start: Go(); break;
            case AppOrder.Moved:
                direction = command.Direction != 0 ? command.Direction : command.Console;
                Draw();
                break;
        }
        return true;
    }

    private void Go()
    {
        if (!start(menu.Here)) desk.Felt(Feel.Refused);
    }

    public void Tick()
    {
        Draw();
        desk.Row.Stage.Tick(desk.Seen);
    }

    private void Draw()
    {
        paint.Show(new([.. menu.Apps.Select(app => app.Name)], menu.Index, menu.Here.Name, "Opens in a window of its own", ["Open"], 0, false, desk.Said));
        desk.Row.ShowStage(new(ModelKind.World, "apps", "", null), direction, desk.Settings.ReducedMotion);
    }
}

// Once, before the very first app: what the buttons do there. Painted like the settings.
internal sealed class AppHelp(Desk desk) : IScreen
{
    private Action? go;
    private int row;

    public string Trace => "Apps,help";
    public bool Covers => true;
    public bool Asks => true;
    public (HintKey Key, string Label)[]? Hints => hints;
    private static readonly (HintKey, string)[] hints = [(HintKey.Accept, "Go on"), (HintKey.Back, "Not now")];
    private SettingsLine[] Lines => AppMenu.Buttons(desk.Hints.Current == Hint.PlayStation, desk.Settings.SwapConfirm);
    public SettingsView? Rows => shown ??= new(0, Lines, row, desk.Settings, false, hints) { Heading = "Apps with the controller", Back = "Apps", Groups = ["Buttons"] };
    private SettingsView? shown;

    internal void Enter(Action go)
    {
        (this.go, row, shown) = (go, 0, null);
        desk.Layer = this;
        desk.Release();
    }

    public void Close() => (go, shown) = (null, null);

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0)
        {
            int next = Math.Clamp(row + command.Direction, 0, Lines.Length - 1);
            if (next != row) (row, shown) = (next, null);
        }
        else if (command.Accept)
        {
            var then = go;
            desk.Store.Change(desk.Settings with { AppsKnown = true });
            desk.Lift();
            desk.Release();
            then?.Invoke();
        }
        else if (command.Back)
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
