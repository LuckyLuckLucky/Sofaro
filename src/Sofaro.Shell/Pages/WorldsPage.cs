using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// The main menu, and behind the world of the emulated games the choice of a console. Both are one object on the stage and its text.
internal sealed class WorldsPage(Desk desk, WorldScreen paint, KeyPage keys) : IScreen
{
    private WorldMenu? made;
    private ConsoleMenu? consolesMade;
    private WorldMenu Menu => made ??= new(() => desk.Worlds);
    private ConsoleMenu Consoles => consolesMade ??= new(() => desk.List.Worlds.FirstOrDefault(one => one.HasConsoles), desk.List.CountOf);
    private bool InConsoles => desk.Screen == AppScreen.Consoles;
    private int direction = 1;
    private long opened;
    private (WorldView[] From, string Place, Game? Game)? face; // Asked in every picture, and looked for only when something has changed.

    // The console the player stands on, for its sound.
    internal string? Console => InConsoles ? Consoles.Here : null;

    public string Trace => InConsoles ? $"Consoles,{Consoles.Here}" : $"Worlds,{Menu.Here?.Name} {Menu.Button}";

    // A game that starts belongs on home, and nothing behind this moves.
    public bool Covers => true;
    public bool HasObject => true;

    public (HintKey Key, string Label)[]? Hints => Menu.Here == null ? emptyHints : InConsoles ? desk.Hints.Current == Hint.Keyboard || Menu.Here!.Consoles.Length <= 5 ? fewHints : consoleHints : Menu.Here?.Next == null ? plainHints : nextHints;
    private static readonly (HintKey, string)[] plainHints = [(HintKey.Accept, "Select"), (HintKey.Search, "Search"), (HintKey.Section, "World"), (HintKey.Back, "Menu")],
        nextHints = [(HintKey.Accept, "Select"), (HintKey.Details, "Play next"), (HintKey.Search, "Search"), (HintKey.Section, "World"), (HintKey.Back, "Menu")],
        consoleHints = [(HintKey.Accept, "Select"), (HintKey.Search, "Search"), (HintKey.Letter, "5 consoles"), (HintKey.Back, "Main menu")],
        emptyHints = [(HintKey.Back, "Menu")],
        // The keyboard has no key for five at once. And among five or fewer nobody needs it.
        fewHints = [(HintKey.Accept, "Select"), (HintKey.Search, "Search"), (HintKey.Back, "Main menu")];

    // Sofaro begins here, with the world that was played last.
    internal void Begin() => Menu.Begin(desk.List.Worlds.Select(one => one.Continue).OfType<WorldGame>().FirstOrDefault(game => game.Id == desk.List.LastPlayed)?.Console);

    public void Open()
    {
        direction = 1;
        opened = System.Environment.TickCount64;
        if (InConsoles) Consoles.Begin(desk.List.ConsoleFilter);
        else Menu.Again(opened: true);
        Draw();
    }

    public void Close()
    {
        paint.Show(null);
        if (frames.Count > 0) File.AppendAllLines(Path.Combine(desk.Folder, "stage.csv"), frames.Select(ms => ms.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)));
        frames.Clear();
        last = 0;
        // Between these two the object only changes.
        desk.Row.CloseStage();
    }

    public bool Input(Commands command, long at)
    {
        int before = InConsoles ? Consoles.Index : Menu.Index;
        var order = InConsoles ? Consoles.Press(command) : Menu.Press(command);
        direction = command.Direction != 0 ? command.Direction : command.Console != 0 ? command.Console : Math.Sign(command.Jump);
        switch (order)
        {
            case WorldOrder.Play when Menu.Chosen is { } game:
                // As if it had been chosen on home, where the player finds it again after the game.
                if (!desk.List.Open(new("home", game.Console, GameLists.All, game.Id, 0))) break;
                desk.Before = AppScreen.Worlds;
                return false;
            case WorldOrder.Games:
                Choose(InConsoles ? Consoles.Here! : Menu.Here!.Consoles[0]);
                break;
            case WorldOrder.Consoles: desk.Show(AppScreen.Consoles); break;
            case WorldOrder.Apps: desk.Show(AppScreen.Apps); break;
            case WorldOrder.Menu: desk.Show(InConsoles ? AppScreen.Worlds : AppScreen.Menu); break;
            case WorldOrder.Search:
                // From here it looks through everything, and not through the list that happened to be open last.
                desk.Step(() => desk.List.ToConsole(0));
                desk.Before = desk.Screen;
                desk.Show(AppScreen.Home);
                keys.OpenSearch();
                break;
        }
        if (desk.Page == this && (InConsoles ? Consoles.Index : Menu.Index) != before || order == WorldOrder.Moved) Draw();
        return true;
    }

    private void Choose(string console)
    {
        desk.Step(() =>
        {
            desk.List.ToConsole(1 + Array.IndexOf(desk.List.Consoles, console));
            desk.List.Save();
        });
        desk.Before = desk.Screen;
        desk.Show(AppScreen.Home);
    }

    // The library can change while the page is open.
    public void Tick()
    {
        // The session that has just ended is written down some pictures after the return, and only then the game can be continued.
        if (!InConsoles && System.Environment.TickCount64 - opened < 500) Menu.Again();
        Draw();
        desk.Row.Stage.Tick(desk.Seen);
        if (!desk.Probe) return;
        // For ScreenRun: how long each picture took while the stage was open.
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (last != 0) frames.Add(System.Diagnostics.Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
        last = now;
    }

    private readonly List<double> frames = [];
    private long last;

    private Game? Face(string place, Func<Game?> find)
    {
        var from = desk.List.Worlds;
        if (face is { } known && ReferenceEquals(known.From, from) && known.Place == place) return known.Game;
        var game = find();
        face = (from, place, game);
        return game;
    }

    private void Draw()
    {
        StageItem? item;
        if (InConsoles)
        {
            var here = Consoles.Here;
            item = here == null ? null : new(ModelKind.Console, Core.Consoles.File(here), here, Face(here, () => desk.List.Face(here)));
            paint.Show(new(Consoles.Consoles, Consoles.Index, here ?? "No consoles", Consoles.Line, ["Show games"], 0, false, desk.Said));
        }
        else
        {
            var here = Menu.Here;
            var game = here is not { Consoles.Length: > 0 } ? null : Face("world " + here.Key, () => here.Continue?.Id is { } id ? desk.List.GameOf(id) : desk.List.Face(here.Consoles[0]));
            item = here == null ? null : new(ModelKind.World, here.Key, here.Consoles.FirstOrDefault() ?? "", game);
            paint.Show(here == null ? new([], 0, "Sofaro", desk.Said != "" ? desk.Said : desk.Games.Searching ? "Looking for your games…" : "No games yet", [], 0, false)
                : new([.. Menu.Worlds.Select(one => one.Name)], Menu.Index, here.Name, here.Line, Menu.Buttons, Menu.Button, here.Continue != null,
                    desk.Said != "" || here.Next == null ? desk.Said : "Play next: ", desk.Said != "" ? "" : here.Next?.Title ?? ""));
        }
        desk.Row.ShowStage(item, direction, desk.Settings.ReducedMotion);
    }
}
