namespace Sofaro.Core;

// One button of a controller, by its place on it. The page shows the name that belongs to the controller of the player.
public enum PadButton { South, East, West, North, View, Menu, Guide, LeftStick, RightStick, LeftShoulder, RightShoulder, LeftTrigger, RightTrigger, Up, Down, Left, Right }

// What one action of RetroArch lies on. Buttons: held together, empty when it lies on nothing. Other: it lies on something Sofaro has no name for.
public sealed record PadShortcut(string Action, PadButton[] Buttons, bool Other = false)
{
    public bool Set => Buttons.Length > 0 || Other;
}

// What stands in the way of filling the empty places. Driver: it numbers the buttons in a way that Sofaro does not know. Loose: the player has shortcuts
// without a button to hold with them, and one would change them all.
public enum ShortcutBlock { None, Driver, Loose }

/// <summary>The shortcuts for a controller as they really are in the settings of RetroArch, and which of the empty ones Sofaro would fill. After Lumen 1.5
/// (Hotkeys.cs). What the player has set is never changed, and no button gets a second meaning.</summary>
public sealed record PadShortcuts(PadShortcut[] All, ShortcutBlock Block, (string Name, string Value)[] Fill)
{
    // The last one is the button that Sofaro would take. View and Menu together are Sofaro's own menu, so quitting never gets a place.
    private static (string Name, string Action, PadButton? Button)[] Scheme =>
    [
        ("menu_toggle", Say.It("RetroArch menu"), PadButton.North), ("save_state", Say.It("Save state"), PadButton.RightShoulder), ("load_state", Say.It("Load state"), PadButton.LeftShoulder),
        ("state_slot_increase", Say.It("Next save slot"), PadButton.Right), ("state_slot_decrease", Say.It("Previous save slot"), PadButton.Left),
        ("hold_fast_forward", Say.It("Faster, while held"), PadButton.RightTrigger), ("rewind", Say.It("Back in time, while held"), PadButton.LeftTrigger),
        ("toggle_fast_forward", Say.It("Faster, on and off"), null), ("pause_toggle", Say.It("Pause"), null), ("screenshot", Say.It("Screenshot"), null), ("fps_toggle", Say.It("Pictures per second"), null),
        ("reset", Say.It("Restart the game"), null), ("disk_eject_toggle", Say.It("Open the disc drive"), null), ("disk_next", Say.It("Next disc"), null), ("close_content", Say.It("Close the game"), null),
        ("exit_emulator", Say.It("Quit RetroArch"), null)
    ];

    // All other actions that can lie on a button. They are not shown, but their buttons are taken.
    private static readonly string[] Others = ["toggle_slowmotion", "hold_slowmotion", "frame_advance", "audio_mute", "volume_up", "volume_down", "play_replay", "record_replay",
        "halt_replay", "replay_slot_increase", "replay_slot_decrease", "disk_prev", "shader_toggle", "shader_hold", "shader_next", "shader_prev", "cheat_toggle", "cheat_index_plus",
        "cheat_index_minus", "recording_toggle", "streaming_toggle", "turbo_fire_toggle", "grab_mouse_toggle", "game_focus_toggle", "toggle_fullscreen", "desktop_menu_toggle",
        "runahead_toggle", "preempt_toggle", "video_filter_toggle", "toggle_statistics", "ai_service", "netplay_ping_toggle", "netplay_host_toggle", "netplay_game_watch",
        "netplay_player_chat", "netplay_fade_chat_toggle", "overlay_next", "osk_toggle", "swap_screens", "screen_layout_next", "toggle_vrr_runloop"];

    // The numbers that the drivers of RetroArch give the buttons, from its files in "autoconfig". A trigger is an axis.
    private static readonly Dictionary<string, Dictionary<PadButton, string>> Drivers = new()
    {
        ["sdl2"] = Numbers("0", "1", "2", "3", "4", "6", "7", "8", "9", "10", "11", "12", "13", "14"),
        ["xinput"] = Numbers("0", "1", "2", "3", "7", "6", "8", "9", "4", "5", "h0up", "h0down", "h0left", "h0right")
    };

    private static Dictionary<PadButton, string> Numbers(string south, string east, string west, string north, string view, string menu, string leftStick, string rightStick,
        string leftShoulder, string rightShoulder, string up, string down, string left, string right) => new()
    {
        [PadButton.South] = south, [PadButton.East] = east, [PadButton.West] = west, [PadButton.North] = north, [PadButton.View] = view, [PadButton.Menu] = menu,
        [PadButton.LeftStick] = leftStick, [PadButton.RightStick] = rightStick, [PadButton.LeftShoulder] = leftShoulder, [PadButton.RightShoulder] = rightShoulder,
        [PadButton.Up] = up, [PadButton.Down] = down, [PadButton.Left] = left, [PadButton.Right] = right, [PadButton.LeftTrigger] = "+4", [PadButton.RightTrigger] = "+5"
    };

    // Whether that setting of RetroArch belongs to this action.
    internal static bool IsFor(string setting, string action) => Scheme.Any(one => one.Action == action && (setting == $"input_{one.Name}_btn" || setting == $"input_{one.Name}_axis"));

    // "View + RB", and with the names of a PlayStation controller "Create + R1".
    public static string Name(PadButton[] buttons, bool playStation) => string.Join(" + ", buttons.Select(button => button switch
    {
        PadButton.South => playStation ? "Cross" : "A",
        PadButton.East => playStation ? "Circle" : "B",
        PadButton.West => playStation ? "Square" : "X",
        PadButton.North => playStation ? "Triangle" : "Y",
        PadButton.View => playStation ? "Create" : "View",
        PadButton.Menu => playStation ? "Options" : "Menu",
        PadButton.Guide => playStation ? "PS" : "Xbox",
        PadButton.LeftStick => "L3",
        PadButton.RightStick => "R3",
        PadButton.LeftShoulder => playStation ? "L1" : "LB",
        PadButton.RightShoulder => playStation ? "R1" : "RB",
        PadButton.LeftTrigger => playStation ? "L2" : "LT",
        PadButton.RightTrigger => playStation ? "R2" : "RT",
        PadButton.Up => Say.It("D-pad up"),
        PadButton.Down => Say.It("D-pad down"),
        PadButton.Left => Say.It("D-pad left"),
        _ => Say.It("D-pad right")
    }));

    // Value reads one setting of RetroArch, without its quotes. Null when it is not there.
    public static PadShortcuts Read(Func<string, string?> value)
    {
        string? Bound(string name) => new[] { "_btn", "_axis" }.Select(kind => value($"input_{name}{kind}")).FirstOrDefault(one => one is not (null or "" or "nul"));
        // RetroArch on Windows takes xinput when nothing is chosen.
        var numbers = Drivers.GetValueOrDefault(value("input_joypad_driver") is { Length: > 0 } driver ? driver : "xinput");
        PadButton? Button(string bound) => numbers?.Where(one => one.Value == bound).Select(one => (PadButton?)one.Key).FirstOrDefault();

        var held = Bound("enable_hotkey");
        var scheme = Scheme;
        var all = scheme.Select(one =>
        {
            if (Bound(one.Name) is not { } bound)
                return new PadShortcut(one.Action, one.Name switch { "menu_toggle" => Combination(value("input_menu_toggle_gamepad_combo")), "exit_emulator" => Combination(value("input_quit_gamepad_combo")), _ => [] });
            if (Button(bound) is not { } button || held != null && Button(held) is null) return new(one.Action, [], Other: true);
            return new(one.Action, held == null ? [button] : [Button(held)!.Value, button]);
        }).ToArray();

        if (numbers == null) return new(all, ShortcutBlock.Driver, []);
        string[] taken = [.. scheme.Select(one => one.Name).Concat(Others).Select(Bound).OfType<string>()];
        var hold = held ?? numbers[PadButton.View];
        List<(string, string)> fill = [];
        foreach (var (name, _, button) in scheme)
            if (button is { } wanted && Bound(name) == null && numbers[wanted] is var number && number != hold && !taken.Contains(number))
                fill.Add(($"input_{name}{(number[0] == '+' ? "_axis" : "_btn")}", number));
        if (fill.Count == 0) return new(all, ShortcutBlock.None, []);
        if (held != null) return new(all, ShortcutBlock.None, [.. fill]);
        return taken.Length > 0 ? new(all, ShortcutBlock.Loose, []) : new(all, ShortcutBlock.None, [("input_enable_hotkey_btn", hold), .. fill]);
    }

    /// <summary>The number of the button to hold, when RetroArch's own menu should lie on it together with Y. Null: it stays as the player has it.
    /// On the button its own files give it, the menu of RetroArch also opens with View and Menu together. That is Sofaro's menu, and after it the other one
    /// lay over the game (seen with 1.21 and xinput on 2026-12-27; Windows reports only the two buttons).</summary>
    public static string? MenuHold(Func<string, string?> value)
    {
        var all = Read(value);
        if (all.Block != ShortcutBlock.None || value("input_joypad_driver") is { Length: > 0 } driver && !Drivers.ContainsKey(driver)) return null;
        var numbers = Drivers[value("input_joypad_driver") is { Length: > 0 } own ? own : "xinput"];
        string view = numbers[PadButton.View], menu = numbers[PadButton.North];
        string? Now(string name) => all.Fill.FirstOrDefault(one => one.Name == name).Value ?? value(name);
        return Now("input_enable_hotkey_btn") == view && Now("input_menu_toggle_btn") == menu ? view : null;
    }

    // Buttons that open the menu or quit without the button to hold (input_combo_type in input_defines.h of RetroArch).
    private static PadButton[] Combination(string? number) => number switch
    {
        "1" => [PadButton.Down, PadButton.West, PadButton.LeftShoulder, PadButton.RightShoulder],
        "2" => [PadButton.LeftStick, PadButton.RightStick],
        "3" => [PadButton.LeftShoulder, PadButton.RightShoulder, PadButton.Menu, PadButton.View],
        "4" => [PadButton.Menu, PadButton.View],
        "5" => [PadButton.LeftStick, PadButton.RightShoulder],
        "6" => [PadButton.LeftShoulder, PadButton.RightShoulder],
        "7" => [PadButton.Menu],
        "8" => [PadButton.View],
        "9" => [PadButton.Down, PadButton.View],
        "10" => [PadButton.LeftTrigger, PadButton.RightTrigger],
        _ => []
    };
}
