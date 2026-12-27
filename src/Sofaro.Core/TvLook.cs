namespace Sofaro.Core;

// How the games in RetroArch look. Flat and Curved: as on a television of their time.
public enum TvLook { Off, Flat, Curved }

// Why there is no choice. NoShaders: RetroArch has not loaded any yet. SwitchedOff: they are off in RetroArch, as after its installation. That one can be changed.
// Driver: what it draws with cannot show them.
public enum TvLookBlock { None, NoShaders, SwitchedOff, Driver }

// Shown on the page of RetroArch.
public sealed record TvLookState(TvLook Look, TvLookBlock Block = TvLookBlock.None)
{
    // The front of a television around the picture. It is independent of the shaders. Null: what RetroArch draws with cannot show it.
    public bool? Frame { get; init; }
}

// What the options of one game can offer, and what holds without a choice of its own. Look: null when its emulator has none for this console.
// Grid: it is that of a handheld, so there is only on and off. Frame: null when it cannot have one.
public sealed record GameLook(TvLook? Look, bool Grid, bool? Frame);

/// <summary>Which of RetroArch's own shaders make a game look old. After Lumen 1.5 (Effects.cs), which laid lines of its own over the picture: the shaders
/// know every point of the game, so their lines sit right at any size. Sofaro brings none, it only names files that RetroArch has.</summary>
public static class TvLookRule
{
    // Names of options in the library. Without a value a game looks as chosen on the page of its emulator.
    public const string Option = "look", FrameOption = "frame";

    // Null: no choice, or one of a newer version.
    public static TvLook? Read(string? value) => value switch { "off" => TvLook.Off, "flat" => TvLook.Flat, "curved" => TvLook.Curved, _ => null };
    public static string Write(TvLook look) => look switch { TvLook.Flat => "flat", TvLook.Curved => "curved", _ => "off" };
    public static bool? ReadFrame(string? value) => value switch { "on" => true, "off" => false, _ => null };
    public static string WriteFrame(bool frame) => frame ? "on" : "off";

    private enum Seen { OnTelevision, InTheHand, Neither }

    // By the names in emulation.json.
    private static readonly HashSet<string> Handhelds = new(StringComparer.Ordinal)
    {
        "Nintendo Game Boy", "Nintendo Game Boy Color", "Nintendo Game Boy Advance", "Nintendo DS", "Nintendo Pokémon mini", "Sega Game Gear", "SNK Neo Geo Pocket", "SNK Neo Geo Pocket Color", "Bandai WonderSwan", "Bandai WonderSwan Color", "Atari Lynx"
    };
    // They drew lines instead of points, were looked into, or stood on a desk with a sharp screen.
    private static readonly HashSet<string> Others = new(StringComparer.Ordinal) { "GCE Vectrex", "Nintendo Virtual Boy", "DOS", "ScummVM" };

    // Their pictures are wider, or stand upright in some of the machines.
    private static readonly HashSet<string> NotFourToThree = new(StringComparer.Ordinal) { "Arcade", "Nintendo GameCube", "Nintendo Wii" };

    // Whether the frame of a television fits around the picture of this console.
    public static bool HasFrame(string console) => console != "" && Of(console) == Seen.OnTelevision && !NotFourToThree.Contains(console);

    // It is made for screens of 16:9, where a picture of 4:3 leaves the same room on both sides.
    public static bool FitsScreen(int width, int height) => height > 0 && Math.Abs(width / (double)height - 16 / 9.0) < .01;

    public static bool IsHandheld(string console) => Of(console) == Seen.InTheHand;

    // The first one that is there counts: the light ones that look right on every console, at any size of the screen, come first.
    private static readonly string[] Flat = ["crt/crt-easymode", "crt/crt-hyllian-fast", "crt/zfast-crt"], Curved = ["crt/crt-geom", "crt/zfast-crt-curvature", "crt/crt-lottes-fast"],
        Hand = ["handheld/lcd-grid-v2", "handheld/zfast-lcd", "handheld/lcd3x"];

    private static Seen Of(string console) => Handhelds.Contains(console) ? Seen.InTheHand : Others.Contains(console) ? Seen.Neither : Seen.OnTelevision;

    // Below the folder of the shaders and without their ending. Empty: this console stays as it is.
    public static string[] Files(TvLook look, string console) => look == TvLook.Off ? [] : Of(console) switch
    {
        Seen.InTheHand => Hand,
        Seen.Neither => [],
        _ => look == TvLook.Curved ? [.. Curved, .. Flat] : [.. Flat, .. Curved]
    };

    // The folder and the ending of the shaders that this driver of RetroArch can show. Null: none of them.
    public static (string Folder, string Ending)? Kind(string? driver) => driver switch
    {
        "gl" => ("shaders_glsl", ".glslp"),
        // Without a choice RetroArch on Windows takes Direct3D 11.
        null or "" or "d3d11" or "d3d10" or "d3d12" or "vulkan" or "glcore" or "metal" => ("shaders_slang", ".slangp"),
        _ => null
    };

    public static TvLook Next(TvLook look) => look switch { TvLook.Off => TvLook.Flat, TvLook.Flat => TvLook.Curved, _ => TvLook.Off };
}
