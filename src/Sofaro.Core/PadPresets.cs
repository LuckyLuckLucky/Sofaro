using System.Globalization;

namespace Sofaro.Core;

// Everything on a controller that can be a key. The last five are the stick that walks: its four directions, and its edge.
public enum PadPart { A, B, X, Y, LeftBumper, RightBumper, LeftTrigger, RightTrigger, LeftStick, RightStick, Up, Down, Left, Right, View, Menu, Forward, Backward, StepLeft, StepRight, Edge }

/// <summary>What one button does: the word for the player, and the key. Held is a second key for a longer press. Then the first one can only be sent when the button is let go.
/// Action is the name the game itself has for it, for a game whose own file tells which key that is.</summary>
public sealed record PadBind(string Does, string Key, string? HeldDoes = null, string? Held = null, string? Action = null);

/// <summary>A kind of game that knows only keyboard and mouse. Pointer: it is played with the pointer. Then the left stick moves that and the directions are those of the right one.
/// Otherwise the left stick walks and the right one looks around, and the pointer comes only in menus.</summary>
public sealed record PadPreset(string Id, string Name, string Help, bool Pointer, IReadOnlyDictionary<PadPart, PadBind> Binds);

public static class PadPresets
{
    private static (PadPart, PadBind)[] Walk => [(PadPart.Forward, new(Say.It("Forward"), "w")), (PadPart.Backward, new(Say.It("Back"), "s")), (PadPart.StepLeft, new(Say.It("Left"), "a")), (PadPart.StepRight, new(Say.It("Right"), "d"))];

    // Made once for each language, because the words stand in it. One object, exchanged as a whole: the thread that sends the keys reads it too.
    private sealed record Table(Language For, PadPreset[] All);
    private static volatile Table? made;
    public static PadPreset[] All
    {
        get
        {
            var language = Say.Now;
            if (made is { } now && ReferenceEquals(now.For, language)) return now.All;
            var all = Build();
            made = new(language, all);
            return all;
        }
    }

    private static PadPreset[] Build() =>
    [
        Make("shooter", Say.It("Shooter"), Say.It("The keys most shooters have. Compare them once with the settings of the game."), false, Walk,
            (PadPart.Edge, new(Say.It("Sprint"), "shift")), (PadPart.A, new(Say.It("Jump"), "space")), (PadPart.B, new(Say.It("Crouch"), "c", Say.It("Lie down"), "ctrl")), (PadPart.X, new(Say.It("Reload"), "r", Say.It("Use"), "f")), (PadPart.Y, new(Say.It("Next weapon"), "wheeldown")),
            (PadPart.LeftTrigger, new(Say.It("Aim"), "mouse2")), (PadPart.RightTrigger, new(Say.It("Fire"), "mouse1")), (PadPart.LeftBumper, new(Say.It("Special grenade"), "q")), (PadPart.RightBumper, new(Say.It("Grenade"), "g")),
            (PadPart.LeftStick, new(Say.It("Sprint"), "shift")), (PadPart.RightStick, new(Say.It("Melee"), "e")), (PadPart.Up, new(Say.It("Slot 4"), "4")), (PadPart.Right, new(Say.It("Slot 5"), "5")), (PadPart.Down, new(Say.It("Slot 6"), "6")), (PadPart.Left, new(Say.It("Slot 3"), "3")),
            (PadPart.View, new(Say.It("Scores"), "tab")), (PadPart.Menu, new(Say.It("Menu"), "esc"))),
        // The actions are those of its options.txt, and the keys the ones a new game has there.
        Make("minecraft", Say.It("Minecraft"), Say.It("For Minecraft without a mod for controllers. A mod such as Controlify is better: it knows the menus too."), false,
            [(PadPart.Forward, new(Say.It("Forward"), "w", Action: "key.forward")), (PadPart.Backward, new(Say.It("Back"), "s", Action: "key.back")), (PadPart.StepLeft, new(Say.It("Left"), "a", Action: "key.left")), (PadPart.StepRight, new(Say.It("Right"), "d", Action: "key.right"))],
            (PadPart.A, new(Say.It("Jump"), "space", Action: "key.jump")), (PadPart.B, new(Say.It("Drop"), "q", Action: "key.drop")), (PadPart.X, new(Say.It("Other hand"), "f", Action: "key.swapOffhand")), (PadPart.Y, new(Say.It("Inventory"), "e", Action: "key.inventory")),
            (PadPart.LeftTrigger, new(Say.It("Use, place"), "mouse2", Action: "key.use")), (PadPart.RightTrigger, new(Say.It("Hit, dig"), "mouse1", Action: "key.attack")), (PadPart.LeftBumper, new(Say.It("Item before"), "wheelup")), (PadPart.RightBumper, new(Say.It("Next item"), "wheeldown")),
            (PadPart.LeftStick, new(Say.It("Sprint"), "ctrl", Action: "key.sprint")), (PadPart.RightStick, new(Say.It("Sneak"), "shift", Action: "key.sneak")), (PadPart.Up, new(Say.It("Change the view"), "f5", Action: "key.togglePerspective")), (PadPart.Down, new(Say.It("Pick this block"), "mouse3", Action: "key.pickItem")),
            (PadPart.View, new(Say.It("Players"), "tab", Action: "key.playerlist")), (PadPart.Menu, new(Say.It("Menu"), "esc"))),
        Make("pointer", Say.It("With the pointer"), Say.It("For strategy, building and point and click. The left stick moves the pointer, the right one the map."), true,
            [(PadPart.Forward, new(Say.It("Map up"), "up")), (PadPart.Backward, new(Say.It("Map down"), "down")), (PadPart.StepLeft, new(Say.It("Map left"), "left")), (PadPart.StepRight, new(Say.It("Map right"), "right"))],
            (PadPart.A, new(Say.It("Click"), "mouse1")), (PadPart.X, new(Say.It("Right click"), "mouse2")), (PadPart.B, new(Say.It("Back"), "esc")), (PadPart.Y, new(Say.It("Pause"), "space")), (PadPart.LeftBumper, new(Say.It("Farther away"), "wheeldown")), (PadPart.RightBumper, new(Say.It("Closer"), "wheelup")),
            (PadPart.LeftTrigger, new(Say.It("Shift"), "shift")), (PadPart.RightTrigger, new(Say.It("Ctrl"), "ctrl")), (PadPart.Left, new("1", "1")), (PadPart.Up, new("2", "2")), (PadPart.Right, new("3", "3")), (PadPart.Down, new("4", "4")),
            (PadPart.View, new(Say.It("Tab"), "tab")), (PadPart.Menu, new(Say.It("Menu"), "esc")))
    ];

    public static PadPreset? Of(string? id) => All.FirstOrDefault(one => one.Id == id);

    private static PadPreset Make(string id, string name, string help, bool pointer, (PadPart Part, PadBind Bind)[] stick, params (PadPart Part, PadBind Bind)[] rest) =>
        new(id, name, help, pointer, stick.Concat(rest).ToDictionary(one => one.Part, one => one.Bind));
}

/// <summary>What the player has set for one game: a kind, the speed of the view, and keys of their own. It lies as one line of text with the options of the game,
/// "shooter;speed=12;A=e". No line means that Sofaro sends nothing, and that is the normal state of every game.</summary>
public sealed record PadSetup(string Kind, int Speed = PadSetup.Middle, IReadOnlyDictionary<PadPart, string>? Own = null)
{
    public PadPreset Preset => PadPresets.Of(Kind)!;

    public const string Option = "Keys for the controller";
    public const int Slowest = 1, Middle = 10, Fastest = 20;

    // A line that a newer Sofaro or a hand has written: what is not known is left out, and without a known kind nothing is sent.
    public static PadSetup? Read(string? line)
    {
        var parts = (line ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || PadPresets.Of(parts[0]) is not { } preset) return null;
        var setup = new PadSetup(preset.Id);
        foreach (var part in parts.Skip(1))
        {
            if (part.Split('=') is not [var name, var value]) continue;
            if (name == "speed") { if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int speed)) setup = setup.Faster(speed - setup.Speed); }
            // Exactly one name: TryParse also takes numbers, and "B,X" as the sum of both.
            else if (Enum.TryParse(name, out PadPart one) && Enum.IsDefined(one) && one.ToString() == name) setup = setup.With(one, value);
        }
        return setup;
    }

    public string Line => string.Join(';', [Kind, .. Speed == Middle ? Array.Empty<string>() : [$"speed={Speed.ToString(CultureInfo.InvariantCulture)}"],
        .. (Own ?? Nothing).OrderBy(one => one.Key).Select(one => $"{one.Key}={one.Value}")]);

    private static readonly Dictionary<PadPart, string> Nothing = [];

    public PadSetup Faster(int step) => this with { Speed = (int)Math.Clamp((long)Speed + step, Slowest, Fastest) };

    // Null or an unknown key: back to the kind. The key of the kind itself is a choice as well: the file of the game can say another one. A button the kind does not use stays without a key.
    public PadSetup With(PadPart part, string? key)
    {
        if (!Preset.Binds.ContainsKey(part)) return this;
        var next = new Dictionary<PadPart, string>(Own ?? Nothing);
        if (PcKeys.Of(key) == null) next.Remove(part);
        else next[part] = key!;
        return this with { Own = next.Count == 0 ? null : next };
    }

    /// <summary>What is sent, for each button. The choice of the player wins, then what the file of the game says, then the kind.</summary>
    public IReadOnlyDictionary<PadPart, PadBind> Binds(IReadOnlyDictionary<string, string>? game = null) => Preset.Binds.ToDictionary(one => one.Key, one =>
        Own?.GetValueOrDefault(one.Key) is { } own ? one.Value with { Key = own }
        : one.Value.Action is { } action && game?.GetValueOrDefault(action) is { } set && PcKeys.Of(set) != null ? one.Value with { Key = set } : one.Value);

    /// <summary>For "Shortcuts" in the menu over the game: what it does, and with which button.</summary>
    public (string Name, string Buttons)[] Words(bool playStation) =>
    [
        .. Preset.Pointer ? [(Say.It("Pointer"), Say.It("Left stick"))] : new[] { (Say.It("Walk"), Say.It("Left stick")), (Say.It("Look around"), Say.It("Right stick")) },
        .. Preset.Binds.Where(one => one.Key < PadPart.Forward).OrderBy(one => one.Key).SelectMany(one => Two(one.Key, one.Value, playStation)),
        .. Preset.Binds.TryGetValue(PadPart.Edge, out var edge) ? [(Does(PadPart.Edge, edge), Say.It("Left stick, to its edge"))] : Array.Empty<(string, string)>(),
        .. Preset.Pointer ? Array.Empty<(string, string)>() : [(Say.It("Pointer on or off"), Say.It($"{Button(PadPart.View, playStation)}, held"))]
    ];

    // With a key of their own the word of the kind can be wrong. The key is always right.
    private string Does(PadPart part, PadBind bind) => Own?.GetValueOrDefault(part) is { } own && own != bind.Key ? PcKeys.Of(own)!.Name : bind.Does;

    private IEnumerable<(string, string)> Two(PadPart part, PadBind bind, bool playStation)
    {
        string button = Button(part, playStation);
        yield return (Does(part, bind), button);
        if (bind is { Held: not null, HeldDoes: { } does }) yield return (does, Say.It($"{button}, held"));
    }

    /// <summary>The button by the name that stands on it. The directions of the stick are words.</summary>
    public static string Button(PadPart part, bool playStation) => part switch
    {
        PadPart.A => playStation ? "Cross" : "A", PadPart.B => playStation ? "Circle" : "B", PadPart.X => playStation ? "Square" : "X", PadPart.Y => playStation ? "Triangle" : "Y",
        PadPart.LeftBumper => playStation ? "L1" : "LB", PadPart.RightBumper => playStation ? "R1" : "RB", PadPart.LeftTrigger => playStation ? "L2" : "LT", PadPart.RightTrigger => playStation ? "R2" : "RT",
        PadPart.LeftStick => playStation ? "L3" : "LS", PadPart.RightStick => playStation ? "R3" : "RS", PadPart.View => playStation ? "Create" : "View", PadPart.Menu => playStation ? "Options" : "Menu",
        PadPart.Up => Say.It("D-pad up"), PadPart.Down => Say.It("D-pad down"), PadPart.Left => Say.It("D-pad left"), PadPart.Right => Say.It("D-pad right"),
        PadPart.Forward => Say.It("Stick up"), PadPart.Backward => Say.It("Stick down"), PadPart.StepLeft => Say.It("Stick left"), PadPart.StepRight => Say.It("Stick right"), _ => Say.It("Stick at its edge")
    };
}
