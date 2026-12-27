using System.Globalization;
using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

// One value. Standard: it is only changed while it still has this value, which the emulator chose itself. Then the choice of the player stays.
// Only: whether it is wanted at all, by the whole text of the file.
internal sealed record PresetValue(string Section, string Name, string Value, SetupTopic Topic, string? Standard = null, Func<string, bool>? Only = null);

// Values of one file. With a controller of the player in it (Taken finds one) the values for the controller are left out.
// Whole: the text of a file that Sofaro writes as one piece, and only when there is none, or when Untouched says that nobody has set it up yet.
// Core: only when RetroArch has this one, for the file with the options of a core.
// Empty: what stands in the file when there is none yet and the values need something around them.
internal sealed record PresetFile(string Path, SettingsKind Kind, PresetValue[] Values, Func<string, bool>? Taken = null, string? Whole = null, Func<string, bool>? Untouched = null, string? Core = null, string Empty = "");

// Where an emulator keeps its settings. Marker: a file or folder beside the program that decides it. Without one the main file has to be there.
internal sealed record PresetPlace(string Folder, string? Marker = null);

// Fresh: it takes a file with only a few values in it. The others get their settings only after their first start: PCSX2 for example asks whether it
// may throw such a file away. XboxOnly: its values name an Xbox controller, every other one has to be chosen in the emulator.
// PadByHand: it wants the number of the one controller of this player, so nobody can write it for them.
internal sealed record Preset(string Emulator, PresetPlace[] Places, string Main, PresetFile[] Files, bool Fresh = false, bool XboxOnly = false, bool PadByHand = false);

// How emulators ask nothing, know the controller and show a sharper picture. After Lumen 1.5 (EmuConfig.cs), without its folders for BIOS files and games:
// Sofaro starts every game itself and reads the BIOS folder of the emulator, so it leaves both alone. Fullscreen needs no file, it stands in the start
// (emulation.json). DuckStation is not here: its licence counts settings made by others as a change of the program, and its start asks nothing.
// Names looked up in the source of each emulator, December 2026.
internal static class EmulatorPresets
{
    private const SetupTopic Questions = SetupTopic.Questions, Controller = SetupTopic.Controller, Picture = SetupTopic.Picture;

    public const string Refuses = "DuckStation";

    public static readonly Preset[] All = For(CultureInfo.InvariantCulture);

    // The same for a language: the consoles speak it when they know it, as long as nobody has chosen another one.
    // Pad: what the player holds. Dolphin and melonDS can be set up for one from Sony too, Cemu and RPCS3 only for one from Xbox.
    public static Preset[] For(CultureInfo language, SetupPad pad = SetupPad.Xbox) =>
    [
        // It knows controllers by itself. In exclusive fullscreen nothing can lie over the game, not even the menu.
        new("RetroArch", [new("{dir}"), new("{roaming}/RetroArch"), new("{dir}", "retroarch.exe")], "retroarch.cfg",
            [new("retroarch.cfg", SettingsKind.Ini,
            [
                new("", "quit_press_twice", "\"false\"", Questions),
                // Switched on without an account it complains at the start of every game. Sofaro never writes an account into it.
                new("", "cheevos_enable", "\"false\"", Questions, Only: WithoutAccount),
                new("", "input_autodetect_enable", "\"true\"", Controller),
                // View and Menu together are the menu of Sofaro, and RetroArch would open its own one with them too. The number of View depends on the driver.
                new("", "input_enable_hotkey_btn", "\"7\"", Controller, Only: text => MenuHold(text) == "7"),
                new("", "input_enable_hotkey_btn", "\"4\"", Controller, Only: text => MenuHold(text) == "4"),
                new("", "input_menu_toggle_btn", "\"3\"", Controller, Only: text => MenuHold(text) != null),
                new("", "video_windowed_fullscreen", "\"true\"", Picture)
            ]),
            // GLideN64 draws at 640 x 480 otherwise, whatever the screen can do.
            new("config/Mupen64Plus-Next/Mupen64Plus-Next.opt", SettingsKind.Ini, [new("", "mupen64plus-43screensize", "\"1440x1080\"", Picture, "\"640x480\"")], Core: "mupen64plus_next")], Fresh: true),
        new("Dolphin", [new("{dir}/User", "portable.txt"), new("{documents}/Dolphin Emulator"), new("{roaming}/Dolphin Emulator")], "Config/Dolphin.ini",
        [
            new("Config/GCPadNew.ini", SettingsKind.Ini, Block("GCPad1", Held(GameCube, pad)), text => HasDevice(text, "GCPad1")),
            new("Config/WiimoteNew.ini", SettingsKind.Ini, Block("Wiimote1", Held(Wii, pad)), text => HasDevice(text, "Wiimote1")),
            new("Config/GFX.ini", SettingsKind.Ini,
            [
                new("Settings", "InternalResolution", "3", Picture, "1"),
                // Exclusive fullscreen otherwise, and there nothing can lie over the game.
                new("Settings", "BorderlessFullscreen", "True", Picture, "False"),
                // Otherwise a game stutters each time it shows something new.
                new("Settings", "ShaderCompilationMode", "2", Picture, "0"),
                new("Settings", "WaitForShadersBeforeStarting", "True", Picture, "False")
            ]),
            // Always in the list, also without a value: taking it back has to know the file in every language.
            new("Config/Dolphin.ini", SettingsKind.Ini, Speaks(ConsoleLanguage.GameCube(language), "0", "Core", "SelectedLanguage"))
        ], Fresh: true, XboxOnly: pad == SetupPad.Xbox),
        new("PCSX2", [new("{dir}", "portable.txt"), new("{dir}", "portable.ini"), new("{documents}/PCSX2")], "inis/PCSX2.ini",
            [new("inis/PCSX2.ini", SettingsKind.Ini,
            [
                new("UI", "ConfirmShutdown", "false", Questions),
                new("UI", "SetupWizardIncomplete", "false", Questions),
                new("UI", "HideMouseCursor", "true", Questions),
                new("AutoUpdater", "CheckAtStartup", "false", Questions),
                new("InputSources", "SDL", "true", Controller),
                .. Block("Pad1", PlayStation2),
                new("EmuCore/GS", "upscale_multiplier", "2", Picture, "1")
            ], HasPad)]),
        new("Cemu", [new("{dir}/portable", "portable"), new("{dir}"), new("{roaming}/Cemu")], "settings.xml",
        [
            new("settings.xml", SettingsKind.Xml, [new("", "check_update", "false", Questions), .. Speaks(ConsoleLanguage.WiiU(language), "1", "", "console_language")], Empty: CemuEmpty),
            new("controllerProfiles/controller0.xml", SettingsKind.Xml, [], Whole: WiiU)
        ], Fresh: true, XboxOnly: true),
        // Qt writes beside each value whether it is still the default one, and reads the value only when it is not.
        new("Azahar", [new("{dir}/user", "user"), new("{roaming}/Azahar")], "config/qt-config.ini",
            [new("config/qt-config.ini", SettingsKind.Ini,
            [
                .. Qt("UI", "confirmClose", "false", Questions),
                .. Qt("Miscellaneous", "check_for_update_on_start", "false", Questions),
                .. Qt("Renderer", "resolution_factor", "3", Picture, "1")
            ])], Fresh: true, PadByHand: true),
        // It knows controllers by itself.
        new("PPSSPP", [new("{dir}/memstick"), new("{documents}/PPSSPP")], "PSP/SYSTEM/ppsspp.ini",
            [new("PSP/SYSTEM/ppsspp.ini", SettingsKind.Ini, [new("General", "FirstRun", "False", Questions), new("General", "CheckForNewVersion", "False", Questions)])]),
        new("RPCS3", [new("{dir}/portable", "portable"), new("{dir}")], "config/config.yml",
        [
            new("config/config.yml", SettingsKind.Yaml, [new("Miscellaneous", "Exit RPCS3 when process finishes", "true", Questions), .. Speaks(ConsoleLanguage.PlayStation3(language), "English (US)", "System", "Language")]),
            new("GuiConfigs/CurrentSettings.ini", SettingsKind.Ini,
                [new("main_window", "infoBoxEnabledWelcome", "false", Questions), new("main_window", "confirmationBoxExitGame", "false", Questions)]),
            new("config/input_configs/global/Default.yml", SettingsKind.Yaml, [], Whole: PlayStation3,
                Untouched: text => SettingsText.Read(SettingsKind.Yaml, text, "Player 1 Input", "Handler", out _)?.Trim('"') is null or "Null" or "Keyboard")
        ], XboxOnly: true),
        new("Vita3K", [new("{dir}/portable", "portable"), new("{dir}"), new("{roaming}/Vita3K/Vita3K")], "config.yml",
            [new("config.yml", SettingsKind.Yaml, [new("", "show-welcome", "false", Questions), new("", "check-for-updates-mode", "0", Questions, "1"), new("", "resolution-multiplier", "2", Picture, "1"),
                .. Speaks(ConsoleLanguage.Vita(language), "1", "", "sys-lang")])]),
        // It knows controllers by itself.
        new("xemu", [new("{dir}"), new("{roaming}/xemu/xemu")], "xemu.toml",
            [new("xemu.toml", SettingsKind.Toml, [new("general", "show_welcome", "false", Questions), new("general.updates", "check", "false", Questions)])]),
        // Every button is without one after its installation. The numbers are those of SDL for an Xbox controller.
        new("melonDS", [new("{dir}/portable", "portable"), new("{dir}", "portable.txt"), new("{dir}"), new("{roaming}/melonDS")], "melonDS.toml", [new("melonDS.toml", SettingsKind.Toml, Block("Instance0.Joystick", pad == SetupPad.Xbox ? NintendoDs : NintendoDsSony), HasButtons, Empty: MelonDsEmpty)], Fresh: true, XboxOnly: pad == SetupPad.Xbox),
        new("Ryujinx", [new("{dir}/portable", "portable"), new("{roaming}/Ryujinx")], "Config.json",
            [new("Config.json", SettingsKind.Json,
            [
                new("", "show_confirm_exit", "false", Questions),
                new("", "check_updates_on_start", "false", Questions),
                new("", "update_checker_type", "\"Off\"", Questions),
                .. Speaks(ConsoleLanguage.Switch(language) is { } name ? $"\"{name}\"" : null, "\"AmericanEnglish\"", "", "system_language")
            ])], PadByHand: true)
    ];

    // English is what they begin with. It is written only over a language that Sofaro has set before.
    private static PresetValue[] Speaks(string? language, string english, string section, string name) => [new(section, name, language ?? english, SetupTopic.Language, english)];

    private static PresetValue[] Block(string section, string pairs) => [.. pairs.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => line.Split(" = ", 2)).Select(pair => new PresetValue(section, pair[0], pair[1], Controller))];

    private static PresetValue[] Qt(string section, string name, string value, SetupTopic topic, string? standard = null) =>
        [new(section, name, value, topic, standard), new(section, name + @"\default", "false", topic, standard == null ? null : "true")];

    private static bool WithoutAccount(string text)
    {
        string Now(string name) => SettingsText.Read(SettingsKind.Ini, text, "", name, out _)?.Trim('"') ?? "";
        return Now("cheevos_enable") == "true" && Now("cheevos_username") == "" && Now("cheevos_token") == "";
    }

    private static string? MenuHold(string text) => PadShortcuts.MenuHold(name => SettingsText.Read(SettingsKind.Ini, text, "", name, out _)?.Trim('"'));

    // A keyboard is what Dolphin chooses itself.
    private static bool HasDevice(string text, string section) =>
        SettingsText.Read(SettingsKind.Ini, text, section, "Device", out _) is { Length: > 0 } device && !device.Contains("Keyboard", StringComparison.OrdinalIgnoreCase);

    private static bool HasPad(string text) => new[] { "Cross", "Up", "Start", "LUp" }.Any(button =>
        SettingsText.Read(SettingsKind.Ini, text, "Pad1", button, out _) is { Length: > 0 } bound && !bound.StartsWith("Keyboard", StringComparison.OrdinalIgnoreCase));

    private static bool HasButtons(string text) => new[] { "A", "B", "X", "Y", "L", "R", "Select", "Start", "Up", "Down", "Left", "Right" }.Any(button =>
        SettingsText.Read(SettingsKind.Toml, text, "Instance0.Joystick", button, out _) is { Length: > 0 } bound && bound != "-1");

    // The same for a controller from Sony. Dolphin knows it through SDL, by the name that SDL gives it, and names the four buttons by their side there
    // (s_sdl_button_names in SDLGamepad.h). Everything else is called the same.
    private static string Held(string xbox, SetupPad pad) => pad == SetupPad.Xbox ? xbox : xbox.Replace("XInput/0/Gamepad", "SDL/0/" + pad switch
        { SetupPad.PlayStation5 => "DualSense Wireless Controller", SetupPad.PlayStation5Edge => "DualSense Edge Wireless Controller", _ => "PS4 Controller" })
        .Replace("`Button A`", "`Button S`").Replace("`Button B`", "`Button E`").Replace("`Button X`", "`Button W`").Replace("`Button Y`", "`Button N`");

    // By their place, as on the console: A is on the right there. A direction is the hat (0x100 and its side) and the left stick (0x10000, the axis above
    // it and 0x100000 for its lower half) in one number, see joystickButtonDown in EmuInstanceInput.cpp of melonDS 1.1.
    private const string NintendoDs = """
        A = 1
        B = 0
        X = 3
        Y = 2
        L = 4
        R = 5
        Select = 6
        Start = 7
        Up = 17891585
        Down = 16843012
        Left = 1114376
        Right = 65794
        """;

    // SDL reads a controller from Sony itself and numbers its buttons in the order of SDL_CONTROLLER_BUTTON (SDL_hidapi_ps4.c and _ps5.c). A direction is a button there, and the left
    // stick stands above it as before.
    private const string NintendoDsSony = """
        A = 1
        B = 0
        X = 3
        Y = 2
        L = 9
        R = 10
        Select = 4
        Start = 6
        Up = 17891339
        Down = 16842764
        Left = 1114125
        Right = 65550
        """;

    private const string GameCube = """
        Device = XInput/0/Gamepad
        Buttons/A = `Button A`
        Buttons/B = `Button B`
        Buttons/X = `Button X`
        Buttons/Y = `Button Y`
        Buttons/Z = `Shoulder R`
        Buttons/Start = Start
        Main Stick/Up = `Left Y+`
        Main Stick/Down = `Left Y-`
        Main Stick/Left = `Left X-`
        Main Stick/Right = `Left X+`
        Main Stick/Modifier = `Thumb L`
        Main Stick/Calibration = 100.00 141.42 100.00 141.42 100.00 141.42 100.00 141.42
        C-Stick/Up = `Right Y+`
        C-Stick/Down = `Right Y-`
        C-Stick/Left = `Right X-`
        C-Stick/Right = `Right X+`
        C-Stick/Calibration = 100.00 141.42 100.00 141.42 100.00 141.42 100.00 141.42
        Triggers/L = `Trigger L`
        Triggers/R = `Trigger R`
        Triggers/L-Analog = `Trigger L`
        Triggers/R-Analog = `Trigger R`
        D-Pad/Up = `Pad N`
        D-Pad/Down = `Pad S`
        D-Pad/Left = `Pad W`
        D-Pad/Right = `Pad E`
        Rumble/Motor = `Motor L` | `Motor R`
        """;

    // Wii Remote with Nunchuk. The right stick points, the shoulder button on the right shakes.
    private const string Wii = """
        Source = 1
        Device = XInput/0/Gamepad
        Extension = Nunchuk
        Buttons/A = `Button A`
        Buttons/B = `Trigger R`
        Buttons/1 = `Button X`
        Buttons/2 = `Button Y`
        Buttons/- = Back
        Buttons/+ = Start
        Buttons/Home = `Thumb R`
        D-Pad/Up = `Pad N`
        D-Pad/Down = `Pad S`
        D-Pad/Left = `Pad W`
        D-Pad/Right = `Pad E`
        IR/Up = `Right Y+`
        IR/Down = `Right Y-`
        IR/Left = `Right X-`
        IR/Right = `Right X+`
        Shake/X = `Shoulder R`
        Shake/Y = `Shoulder R`
        Shake/Z = `Shoulder R`
        Nunchuk/Buttons/C = `Shoulder L`
        Nunchuk/Buttons/Z = `Trigger L`
        Nunchuk/Stick/Up = `Left Y+`
        Nunchuk/Stick/Down = `Left Y-`
        Nunchuk/Stick/Left = `Left X-`
        Nunchuk/Stick/Right = `Left X+`
        Nunchuk/Shake/X = `Thumb L`
        Nunchuk/Shake/Y = `Thumb L`
        Nunchuk/Shake/Z = `Thumb L`
        Rumble/Motor = `Motor L` | `Motor R`
        """;

    // The first controller of SDL, so Xbox, PlayStation and Switch controllers all work.
    private const string PlayStation2 = """
        Type = DualShock2
        Up = SDL-0/DPadUp
        Right = SDL-0/DPadRight
        Down = SDL-0/DPadDown
        Left = SDL-0/DPadLeft
        Triangle = SDL-0/FaceNorth
        Circle = SDL-0/FaceEast
        Cross = SDL-0/FaceSouth
        Square = SDL-0/FaceWest
        Select = SDL-0/Back
        Start = SDL-0/Start
        L1 = SDL-0/LeftShoulder
        L2 = SDL-0/+LeftTrigger
        R1 = SDL-0/RightShoulder
        R2 = SDL-0/+RightTrigger
        L3 = SDL-0/LeftStick
        R3 = SDL-0/RightStick
        LUp = SDL-0/-LeftY
        LRight = SDL-0/+LeftX
        LDown = SDL-0/+LeftY
        LLeft = SDL-0/-LeftX
        RUp = SDL-0/-RightY
        RRight = SDL-0/+RightX
        RDown = SDL-0/+RightY
        RLeft = SDL-0/-RightX
        LargeMotor = SDL-0/LargeMotor
        SmallMotor = SDL-0/SmallMotor
        """;

    private const string PlayStation3 = """
        Player 1 Input:
          Handler: XInput
          Device: XInput Pad #1
          Config:
            Left Stick Left: LS X-
            Left Stick Down: LS Y-
            Left Stick Right: LS X+
            Left Stick Up: LS Y+
            Right Stick Left: RS X-
            Right Stick Down: RS Y-
            Right Stick Right: RS X+
            Right Stick Up: RS Y+
            Start: Start
            Select: Back
            PS Button: Guide
            Square: X
            Cross: A
            Circle: B
            Triangle: Y
            Left: Left
            Down: Down
            Right: Right
            Up: Up
            R1: RB
            R2: RT
            R3: RS
            L1: LB
            L2: LT
            L3: LS

        """;

    // melonDS 1.1 ends at once when its file has "[Instance0.Joystick]" without "[Instance0]", and leaves the file empty (10 of 10 on 2026-12-27).
    private const string MelonDsEmpty = "[Instance0]\nJoystickID = 0\n";

    // What Cemu 2.6 chooses itself at its first start, and does not choose when a file is there already (CemuConfig.h and Load in CemuConfig.cpp): Vulkan, its filter
    // and the loudness. Without them it drew with OpenGL.
    private const string CemuEmpty = """
        <?xml version="1.0" encoding="UTF-8"?>
        <content>
            <Graphic>
                <api>1</api>
                <UpscaleFilter>1</UpscaleFilter>
            </Graphic>
            <Audio>
                <TVVolume>50</TVVolume>
            </Audio>
        </content>

        """;

    // Button of the GamePad and button of XInput. A and B, X and Y lie as on the console, so by their place and not by their name.
    private static readonly string WiiU = $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <emulated_controller>
            <type>Wii U GamePad</type>
            <toggle_display>0</toggle_display>
            <controller>
                <api>XInput</api>
                <uuid>0</uuid>
                <display_name>Controller 1</display_name>
                <rumble>0.5</rumble>
                <axis><deadzone>0.15</deadzone><range>1</range></axis>
                <rotation><deadzone>0.15</deadzone><range>1</range></rotation>
                <trigger><deadzone>0.15</deadzone><range>1</range></trigger>
                <mappings>
        {string.Join('\n', new[] { 13, 12, 15, 14, 8, 9, 42, 43, 4, 5, 0, 1, 2, 3, 6, 7, 39, 45, 44, 38, 41, 47, 46, 40 }
            .Select((button, i) => $"            <entry><mapping>{i + 1}</mapping><button>{button}</button></entry>"))}
                </mappings>
            </controller>
        </emulated_controller>

        """;
}
