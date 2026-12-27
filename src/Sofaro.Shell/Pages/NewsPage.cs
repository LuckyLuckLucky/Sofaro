using Sofaro.Core;

namespace Sofaro.Shell;

// "What is new". Once after an update it lies over the first page, and later it opens from About with everything.
internal sealed class NewsPage(Desk desk) : IScreen
{
    private NewsMenu? menu;
    private bool alone; // It came by itself. Closing it leads to where Sofaro begins, and not into the settings below it.

    public string Trace => $"{desk.Screen},{menu!.View.Heading}/{menu.View.Selected + 1} of {menu.View.Lines.Length}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public StageItem? Subject => new(Sofaro.Integrations.Models.ModelKind.World, "pc", "", null);

    // A new player has nothing old to compare it with. Test runs see it only when they ask for it.
    internal void Begin(bool newPlayer)
    {
        var parts = newPlayer ? [] : WhatsNew.For(desk.Settings.NewsSeen);
        if (desk.Settings.NewsSeen < WhatsNew.Newest) desk.Store.Change(desk.Settings with { NewsSeen = WhatsNew.Newest });
        if (parts.Length == 0) return;
        // The settings lie below it, because they have the room for a page of rows.
        desk.Show(AppScreen.Settings);
        Open(parts, "Home");
        alone = true;
    }

    internal void Enter() => Open(WhatsNew.All.Value, "Settings");

    private void Open(NewsPart[] parts, string back)
    {
        (menu, alone) = (new(desk.Settings, parts, back), false);
        desk.Layer = this;
        desk.Release();
    }

    public void Close() => menu = null;

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0 || command.Console != 0) menu!.Section(command.Page != 0 ? command.Page : command.Console);
        else if (alone && (command.Back || command.Accept)) desk.CloseMenu();
        else if (command.Back)
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
