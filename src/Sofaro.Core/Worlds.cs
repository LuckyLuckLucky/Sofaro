using System.Globalization;

namespace Sofaro.Core;

public enum World { Pc, Emulation, Recompiled, Apps }

// A game that the main menu offers.
public sealed record WorldGame(string Id, string Title, string Console);

// One world of the main menu with what lies in it. Continue is the game that was played last, Next one that was started and not
// played for a long time.
public sealed record WorldView(World World, int Games, string[] Consoles, WorldGame? Continue, WorldGame? Next)
{
    public string Name => World switch { World.Pc => "PC", World.Emulation => "Emulation", World.Apps => "Apps", _ => "Recompiled" };

    // The names of the files with its model.
    public string Key => World switch { World.Pc => "pc", World.Emulation => "emu", World.Apps => "apps", _ => "recomp" };

    // Only the emulated ones lie on several consoles, so only there is a choice between them.
    public bool HasConsoles => World == World.Emulation;
    public string Open => World == World.Apps ? "All apps" : HasConsoles ? "Consoles" : "All games";

    // The web apps are no games, so no console and no hours belong to them.
    public static WorldView OfApps(int count) => new(World.Apps, count, [], null, null);

    public string Line
    {
        get
        {
            if (World == World.Apps) return $"{Games} for films, series and music";
            var games = $"{Games.ToString("N0", CultureInfo.InvariantCulture)} {(Games == 1 ? "game" : "games")}";
            return !HasConsoles ? games : $"{games} on {Consoles.Length} {(Consoles.Length == 1 ? "console" : "consoles")}";
        }
    }

    public static World Of(string console) => console == Core.Consoles.Pc ? World.Pc : console == PriorGame.Recompilation ? World.Recompiled : World.Emulation;
}

// What the main menu wants done. Play: the game that Chosen names. Games: the row of one console, or of all.
public enum WorldOrder { None, Refused, Moved, Play, Games, Consoles, Apps, Menu, Search }

// The main menu: the worlds beside each other, and two buttons in each. A world without games is not there.
public sealed class WorldMenu(Func<WorldView[]> worlds)
{
    private World at;
    private bool second; // The button that opens, and not Continue. Kept by what it is: Continue can come while the player stands on the other one.

    private string? seen; // The game that could be continued at the last press.

    public WorldView[] Worlds => worlds();
    public int Index => Math.Max(0, Array.FindIndex(Worlds, one => one.World == at));
    public WorldView? Here => Worlds is { Length: > 0 } all ? all[Index] : null;
    public WorldGame? Chosen { get; private set; } // What Play starts.

    // The first button is Continue when there is something to continue.
    public string[] Buttons => Here is not { } here ? [] : here.Continue is { } game ? ["Continue " + game.Title, here.Open] : [here.Open];
    public int Button
    {
        get
        {
            Again();
            if (Here is { Continue: not null }) return second ? 1 : 0;
            second = true;
            return 0;
        }
    }

    // The world in which something was played last comes first.
    public void Begin(string? lastConsole)
    {
        if (lastConsole != null) at = WorldView.Of(lastConsole);
        second = false;
    }

    // The page opens again. With another game to continue than before, somebody has played, and that one is what they come back to.
    // Right after a game the hours can come a moment later than the page. Until the first press that is the same thing.
    public void Again(bool opened = false)
    {
        fresh |= opened;
        if (fresh && Here?.Continue is { } game && game.Id != seen) second = false;
    }
    private bool fresh;

    public WorldOrder Press(Commands command)
    {
        // The press is for what the last picture has shown.
        (seen, fresh) = (Here?.Continue?.Id, false);
        if (command.Back) return WorldOrder.Menu;
        if (command.Find) return WorldOrder.Search;
        if (Here is not { } here) return WorldOrder.Refused;
        if (command.Console != 0) return Go(command.Console);
        if (command.Direction != 0)
        {
            int next = Button + command.Direction;
            // Past the last button lies the next world.
            if (next < 0 || next >= Buttons.Length) return Go(command.Direction);
            second = next == Buttons.Length - 1;
            return WorldOrder.Moved;
        }
        if (command.Details)
        {
            Chosen = here.Next;
            return Chosen == null ? WorldOrder.Refused : WorldOrder.Play;
        }
        if (!command.Accept) return WorldOrder.None;
        if (!second && here.Continue != null)
        {
            Chosen = here.Continue;
            return WorldOrder.Play;
        }
        return here.World == World.Apps ? WorldOrder.Apps : here.HasConsoles ? WorldOrder.Consoles : WorldOrder.Games;
    }

    // Goes round at the ends.
    private WorldOrder Go(int step)
    {
        var all = Worlds;
        if (all.Length < 2) return WorldOrder.Refused;
        at = all[((Index + step) % all.Length + all.Length) % all.Length].World;
        second = false;
        return WorldOrder.Moved;
    }
}

// The choice between the consoles, by maker and year as everywhere.
public sealed class ConsoleMenu(Func<WorldView?> world, Func<string, int> games)
{
    private string? at;

    public string[] Consoles => world()?.Consoles ?? [];
    public int Index => Math.Max(0, Array.IndexOf(Consoles, at));
    public string? Here => Consoles is { Length: > 0 } all ? all[Index] : null;
    public string? Beside(int step) => Consoles is { Length: > 1 } all ? all[((Index + step) % all.Length + all.Length) % all.Length] : null;

    public string Line => Here is not { } here ? "" : games(here) is 1 ? "1 game" : $"{games(here).ToString("N0", CultureInfo.InvariantCulture)} games";

    public void Begin(string? console)
    {
        if (console != null && Consoles.Contains(console)) at = console;
    }

    public WorldOrder Press(Commands command)
    {
        if (command.Back) return WorldOrder.Menu;
        if (command.Find) return WorldOrder.Search;
        if (Here == null) return WorldOrder.Refused;
        int step = command.Direction != 0 ? command.Direction : command.Console != 0 ? command.Console : command.Jump * 5;
        if (step == 0) return command.Accept ? WorldOrder.Games : command.Details ? WorldOrder.Refused : WorldOrder.None;
        // Five at once stop at the end, one goes round.
        var next = Math.Abs(step) == 1 ? Beside(step) : Consoles[Math.Clamp(Index + step, 0, Consoles.Length - 1)];
        if (next == null || next == Here) return WorldOrder.Refused;
        at = next;
        return WorldOrder.Moved;
    }
}
