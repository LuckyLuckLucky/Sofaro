using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// Straight to a console or a list. Painted like the settings.
internal sealed class PlacePage(Desk desk) : IScreen
{
    private PlaceMenu? menu;

    public string Trace => $"Places,{menu!.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;

    private (WorldView[] From, int Row, StageItem? Item)? subject; // Asked in every picture, and looked for only when something has changed.

    // The console of the row. A list or a genre has none, there the selected game stands.
    public StageItem? Subject
    {
        get
        {
            var (part, row) = menu!.Chosen;
            if (part != PlacePart.Consoles) return null;
            var from = desk.List.Worlds;
            if (subject is { } known && ReferenceEquals(known.From, from) && known.Row == row) return known.Item;
            var console = row > 0 && row <= desk.List.Consoles.Length ? desk.List.Consoles[row - 1] : null;
            var game = console == null ? null : desk.List.Face(console);
            var item = console == null ? new StageItem(ModelKind.World, "emu", "", null)
                : from.FirstOrDefault(one => !one.HasConsoles && one.Consoles.Contains(console)) is { } world ? new(ModelKind.World, world.Key, console, game)
                : new(ModelKind.Console, Consoles.File(console), console, game);
            subject = (from, row, item);
            return item;
        }
    }

    public void Open() => menu = new(desk.List.Place, desk.Settings);
    public void Close() => (menu, subject) = (null, null);
    public void Tick() => menu!.Update(desk.List.Place);

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Accept || command.Back)
        {
            menu!.Update(desk.List.Place);
            var (part, row) = menu.Chosen;
            // The list it chose is seen on home, also when the menu was opened over the main menu.
            desk.CloseMenu(games: command.Accept);
            if (command.Accept) desk.Home.Turn(() => part switch { PlacePart.Lists => desk.List.ToList(row), PlacePart.Genres => desk.List.ToGenre(row), _ => desk.List.ToConsole(row) }, at);
        }
        return true;
    }
}
