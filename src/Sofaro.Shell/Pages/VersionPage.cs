using Sofaro.Core;

namespace Sofaro.Shell;

// Which console, before the start of a game that is joined out of several. It lies over the options of that game, which have the room for rows.
internal sealed class VersionPage(Desk desk, Action<string> start) : IScreen
{
    private VersionMenu? menu;
    private string game = "";
    private AppScreen from;

    public string Trace => $"{desk.Screen},version/{menu!.View.Selected + 1} of {menu.View.Lines.Length}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public bool Asks => true;

    // False: there is only one, so nobody has to be asked.
    internal bool Enter(Game selected)
    {
        if (LibraryGames.Versions(desk.Games.View.Library, selected.Id) is not { Length: > 1 } all) return false;
        from = desk.Screen;
        desk.OpenOptions();
        if (desk.Screen != AppScreen.Options) return false; // The library still opens.
        game = selected.Id;
        menu = new(desk.Settings, selected.Title ?? selected.Id, all);
        desk.Layer = this;
        desk.Release();
        return true;
    }

    public void Close() => menu = null;

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Accept)
        {
            var (place, same) = (menu!.Chosen, menu.Same);
            if (!same) desk.Games.Edit(library => LibraryEdits.StartFrom(library, game, place));
            Leave();
            start(game);
        }
        else if (command.Back) Leave();
        return true;
    }

    // To where the player pressed A.
    private void Leave()
    {
        if (from == AppScreen.Details)
        {
            desk.Show(AppScreen.Details);
            desk.Files.Ask(desk.List.Current);
        }
        else desk.CloseMenu();
    }
}
