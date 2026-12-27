namespace Sofaro.Core;

public enum AppScreen { Home, Shelf, Details, Menu, Settings, Options, Places, PlayTime, Worlds, Consoles, Art, Apps }

// What an action feels like to the player. Refused: the press was understood, but nothing could happen.
public enum Feel { Move, Accept, Back, Refused, Launch, Return }

// What is physically held in this frame, from every controller and the keyboard together.
// X and Y are -1, 0 or 1. Shoulder is LB or RB, Trigger is LT or RT. West and North are X and Y
// on an Xbox pad. Stick is the right one, pressed. Search, Info and Delete are the keyboard's own keys for what West and North do.
public readonly record struct Buttons(bool Released, int X = 0, int Y = 0, bool Accept = false, bool Back = false,
    int Shoulder = 0, int Trigger = 0, bool West = false, bool North = false, bool View = false,
    bool Start = false, bool Search = false, bool Info = false,
    bool Delete = false, bool Stick = false)
{
    // The only place that gives buttons a meaning. The shelf is one row, so both axes move it. On home up and down choose between its two buttons.
    public Commands On(AppScreen screen) => screen switch
    {
        // With View held, Start belongs to the shortcut that switches between a game and Sofaro.
        AppScreen.Home => new(X, Accept, Back, Trigger, North || Info, West || Search, OpenShelf: Start && !View, Change: X == 0 ? Y : 0, Console: Shoulder, Art: Stick),
        AppScreen.Shelf => new(Row, Accept, Back, Trigger, North || Info, West || Search, Console: Shoulder, Art: Stick),
        AppScreen.Art => new(Row, Accept, Back, Trigger, North || Info, Art: Stick),
        AppScreen.Details => new(Y, Accept, Back, Page: Shoulder, Change: Y == 0 ? X : 0, Options: North || Info, Art: Stick),
        AppScreen.Menu => new(Y, Accept, Back),
        AppScreen.Worlds or AppScreen.Consoles or AppScreen.Apps => new(Row, Accept, Back, Trigger, North || Info, West || Search, Console: Shoulder),
        // Up and down win, so a diagonal never changes a value.
        AppScreen.Settings or AppScreen.Options or AppScreen.Places or AppScreen.PlayTime => new(Y, Accept, Back, Page: Shoulder, Change: Y == 0 ? X : 0, Reset: West || Delete),
        _ => default
    };

    // View goes to the next list, but it is also half of the shortcut View + Menu. So it counts when it is let go, see LoneButton.
    public bool OnlyView => this == new Buttons(false, View: true);

    // Left and up win when both directions are held.
    private int Row => X < 0 || Y < 0 ? -1 : X > 0 || Y > 0 ? 1 : 0;
}

// Buttons as bits, one for each number of Godot. Devices without a mapping can have more buttons than there is room for, and those
// mean nothing here. Without the limit number 32 would be A again.
public static class ButtonBits
{
    public static uint Of(int button) => button is >= 0 and < 32 ? 1u << button : 0;
}

public readonly record struct Commands(int Direction = 0, bool Accept = false, bool Back = false, int Jump = 0,
    bool Details = false, bool Find = false, bool OpenShelf = false, int Page = 0,
    int Change = 0, bool Reset = false, bool Options = false, int Console = 0, bool Art = false)
{
    // Only a direction on its own repeats while it is held. The way through many consoles is one too.
    public bool Repeats => this != default && (this == new Commands(Direction, Change: Change) || this == new Commands(Console: Console));

    // If something came of it. Back and accept win over a direction that is held with them.
    public Feel Feels => Back ? Feel.Back : Accept || Details || Find || OpenShelf || Reset || Options || Art ? Feel.Accept : Feel.Move;
}

// A button that counts when it is let go, and only when nothing else was held with it. One that was already held when the page
// opened means nothing there.
public sealed class LoneButton
{
    private bool ready, down;

    public void Reset() => ready = down = false;

    // One call per frame. True once, when it was let go.
    public bool Frame(bool enabled, bool released, bool alone)
    {
        if (!enabled) Reset();
        else if (released)
        {
            bool pressed = down;
            (ready, down) = (true, false);
            return pressed;
        }
        else if (alone) down = ready || down;
        else Reset();
        // What follows in the same press belongs to it.
        if (down) ready = false;
        return false;
    }
}
