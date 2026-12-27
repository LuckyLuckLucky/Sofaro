using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

/// <summary>Gives a game in RetroArch the look of an old television, by its start alone: "--set-shader" names one of the shaders that lie in RetroArch, and
/// RetroArch saves nothing of it. So nothing is written into its folder and nothing has to be undone. A game, a folder, a console or a whole RetroArch for
/// which the player has saved a shader keeps it: RetroArch itself would prefer ours.
/// The frame of a television is an overlay of RetroArch with a picture of ours. Its settings go along with the start in a file of Sofaro ("--appendconfig").</summary>
/// <remarks>Looked up in video_shader_get_current_shader_preset and video_shader_load_auto_shader_preset of RetroArch 1.21, December 2026. A shader
/// that does not fit the driver, because a core brought its own, is passed over there. Values of "--appendconfig" would be written into the settings of the
/// player at the end (retroarch_main_quit), so with the frame RetroArch saves none: what is changed in its menu during such a game is not kept.</remarks>
public sealed partial class RetroArchLook(string folder, EmulatorSetup setup, string? pictures = null)
{
    private sealed record Kept(TvLook Look, bool Frame = false);
    private readonly string pictures = pictures ?? Path.Combine(Path.GetDirectoryName(typeof(RetroArchLook).Assembly.Location) ?? "", "frame");
    // What RetroArch ever took for a saved shader.
    private static readonly string[] Endings = [".slangp", ".glslp", ".cgp"];
    private readonly string file = Path.Combine(folder, "look.json");

    public TvLook Look => Now.Look;
    public bool Frame => Now.Frame;
    private Kept Now
    {
        get
        {
            try { return File.Exists(file) && JsonSerializer.Deserialize<Kept>(File.ReadAllBytes(file)) is { } kept ? Enum.IsDefined(kept.Look) ? kept : kept with { Look = TvLook.Off } : new(TvLook.Off); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(TvLook.Off); }
        }
    }

    // For the page. Null: this is not RetroArch, or it has never run.
    public TvLookState? State(InstalledEmulator emulator)
    {
        if (Settings(emulator) is not { } settings) return null;
        var block = TvLookRule.Kind(settings.Driver) is not { } kind ? TvLookBlock.Driver
            : TvLookRule.Files(TvLook.Flat, "").Concat(TvLookRule.Files(TvLook.Curved, "")).Any(name => File.Exists(Shader(settings, kind, name))) ? settings.Off ? TvLookBlock.SwitchedOff : TvLookBlock.None : TvLookBlock.NoShaders;
        // Whatever was chosen, nothing of it is seen while they are off.
        return new(block == TvLookBlock.SwitchedOff ? TvLook.Off : Look, block) { Frame = block == TvLookBlock.Driver ? null : Frame };
    }

    // The next look. Only Sofaro's own folder is written to, except for the one time when shaders are still switched off in RetroArch.
    public SetupResult Next(InstalledEmulator emulator)
    {
        if (State(emulator) is not { Block: TvLookBlock.None or TvLookBlock.SwitchedOff } now) return new(Say.It("This is not possible right now."));
        // Written with a copy and never while it runs, like everything else in the folder of an emulator.
        if (now.Block == TvLookBlock.SwitchedOff && setup.Apply(emulator, setup.PlanShaders(emulator)) is { Problem: not null } refused) return refused;
        return Keep(Now with { Look = TvLookRule.Next(now.Look) });
    }

    // The frame on or off for all games. It needs no shaders, so it is there without them too.
    public SetupResult NextFrame(InstalledEmulator emulator) => State(emulator) is { Frame: { } frame } ? Keep(Now with { Frame = !frame }) : new(Say.It("This is not possible right now."));

    private SetupResult Keep(Kept kept)
    {
        try
        {
            Write(file, JsonSerializer.SerializeToUtf8Bytes(kept));
            return new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(Say.It("This could not be saved. Try it again.")); }
    }

    private static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + ".part";
        File.WriteAllBytes(part, bytes);
        File.Move(part, path, true);
    }

    // What the options of a game with this start can offer. Null: nothing, or it is not RetroArch.
    public GameLook? Offers(FoundLaunch launch, InstalledEmulator[] installed, string console, (int Width, int Height)? screen)
    {
        try
        {
            if (launch.Arguments is not ["-L", ..] || Of(launch, installed) is not { } settings || TvLookRule.Kind(settings.Driver) is not { } kind) return null;
            bool look = !settings.Off && TvLookRule.Files(TvLook.Flat, console).Any(name => File.Exists(Shader(settings, kind, name))), frame = CanFrame(settings, console, screen);
            return look || frame ? new(look ? Look : null, TvLookRule.IsHandheld(console), frame ? Frame : null) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { return null; }
    }

    // The same start with the frame of a television, or as it was. Wanted: what was chosen for this game. Screen: the one it is played on, in pixels.
    public FoundLaunch Framed(FoundLaunch launch, InstalledEmulator[] installed, string console, bool? wanted, (int Width, int Height)? screen)
    {
        try
        {
            if (!(wanted ?? Frame) || launch.Arguments is not ["-L", var core, .., var game] || Of(launch, installed) is not { } settings || TvLookRule.Kind(settings.Driver) == null
                || !CanFrame(settings, console, screen) || Own(settings, core, game, [".cfg"], [settings.Configs])) return launch;
            var picture = Picture(screen!.Value.Height);
            if (!File.Exists(picture)) return launch;
            string overlay = Path.Combine(folder, "frame", "frame.cfg"), start = Path.Combine(folder, "frame", "start.cfg");
            Same(overlay, $"overlays = 1\noverlay0_overlay = \"{picture}\"\noverlay0_full_screen = true\noverlay0_descs = 0\n");
            Same(start, string.Concat(StartValues(overlay).Select(one => $"{one.Name} = \"{one.Value}\"\n")));
            // The game stays the last one, others look for it there.
            return launch with { Arguments = [.. launch.Arguments[..^1], "--appendconfig=" + start, game] };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Trace.TraceWarning($"Frame of a game in RetroArch: {error.Message}");
            return launch;
        }
    }

    private static (string Name, string Value)[] StartValues(string overlay) =>
    [
        ("input_overlay", overlay), ("input_overlay_enable", "true"), ("input_overlay_enable_autopreferred", "false"), ("input_overlay_opacity", "1.000000"),
        // Made for buttons on a touch screen: this would take it away as soon as there is a controller.
        ("input_overlay_hide_when_gamepad_connected", "false"), ("input_overlay_behind_menu", "true"), ("input_overlay_show_inputs", "0"), ("input_overlay_auto_scale", "false"),
        ("input_overlay_scale_landscape", "1.000000"), ("input_overlay_aspect_adjust_landscape", "0.000000"), ("input_overlay_x_offset_landscape", "0.000000"), ("input_overlay_y_offset_landscape", "0.000000"),
        // 4:3, so the picture of every core fills the hole. None of all this may end up in the settings of the player.
        ("aspect_ratio_index", "0"), ("config_save_on_exit", "false")
    ];

    private string Picture(int height) => Path.Combine(pictures, height > 1440 ? "television-2160.png" : "television-1080.png");

    // Written only when it says something else, so two starts at once do not get into each other's way.
    private static void Same(string path, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) Write(path, bytes);
    }

    // An overlay of the player stays, and with whole steps of size the picture would not fill the hole.
    private static bool CanFrame(Found settings, string console, (int Width, int Height)? screen) =>
        TvLookRule.HasFrame(console) && screen is var (width, height) && TvLookRule.FitsScreen(width, height) && !settings.OwnFrame && !settings.WholeSteps;

    private Found? Of(FoundLaunch launch, InstalledEmulator[] installed) => installed.FirstOrDefault(one => one.Info.Name == "RetroArch" && one.Program == launch.Program) is { } emulator ? Settings(emulator) : null;

    // The same start, with the look when there is one for this game. Console is the name in emulation.json. Wanted: what was chosen for this game.
    // It never stands in the way of a start.
    public FoundLaunch On(FoundLaunch launch, InstalledEmulator[] installed, string console, TvLook? wanted = null)
    {
        try
        {
            if ((wanted ?? Look) is not (not TvLook.Off and var look) || launch.Arguments is not ["-L", var core, .., var game] || Of(launch, installed) is not { Off: false } settings
                || TvLookRule.Kind(settings.Driver) is not { } kind) return launch;
            if (TvLookRule.Files(look, console).Select(name => Shader(settings, kind, name)).FirstOrDefault(File.Exists) is not { } shader
                || Own(settings, core, game, Endings, [settings.Configs, settings.Home, Path.Combine(settings.Shaders, "presets")])) return launch;
            // The game stays the last one, others look for it there.
            return launch with { Arguments = [.. launch.Arguments[..^1], "--set-shader=" + shader, game] };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Trace.TraceWarning($"Look of a game in RetroArch: {error.Message}");
            return launch;
        }
    }

    private static string Shader(Found settings, (string Folder, string Ending) kind, string name) =>
        Path.Combine(settings.Shaders, kind.Folder, name.Replace('/', Path.DirectorySeparatorChar) + kind.Ending);

    // Whether the player has saved a file with one of these endings that RetroArch would load for this game: a shader, or settings. In doubt it is one.
    private static bool Own(Found settings, string core, string game, string[] endings, string[] places)
    {
        bool IsPreset(string path) => endings.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        if (places.Any(place => endings.Any(ending => File.Exists(Path.Combine(place, "global" + ending))))) return true;
        var info = Path.Combine(settings.Infos, Path.GetFileNameWithoutExtension(core) + ".info");
        var name = File.Exists(info) ? CoreName().Match(File.ReadAllText(info)) : Match.Empty;
        // Without its name nobody knows in which folder it looks.
        if (!name.Success) return Directory.Exists(settings.Configs) && Directory.EnumerateFiles(settings.Configs, "*", SearchOption.AllDirectories).Any(IsPreset);
        var saved = places.Select(place => Path.Combine(place, name.Groups[1].Value.Trim())).Where(Directory.Exists).SelectMany(Directory.GetFiles).Where(IsPreset).Select(one => Path.GetFileNameWithoutExtension(one)!).ToArray();
        if (saved.Length == 0) return false;
        // Named after the core, the folder of the game or the game. In an archive that is the file inside, and only a .zip can be looked into.
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase) { name.Groups[1].Value.Trim(), Path.GetFileName(Path.GetDirectoryName(game)) ?? "", Path.GetFileName(game), Path.GetFileNameWithoutExtension(game) };
        if (Path.GetExtension(game).Equals(".7z", StringComparison.OrdinalIgnoreCase)) return true;
        if (Path.GetExtension(game).Equals(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(game))
        {
            using var zip = ZipFile.OpenRead(game);
            foreach (var one in zip.Entries.Take(200)) names.UnionWith([one.Name, Path.GetFileNameWithoutExtension(one.Name)]);
        }
        return saved.Any(names.Contains);
    }

    private sealed record Found(string Home, bool Off, string? Driver, string Shaders, string Configs, string Infos, bool OwnFrame, bool WholeSteps);

    private Found? Settings(InstalledEmulator emulator)
    {
        if (emulator.Info.Name != "RetroArch" || setup.HomeOf(emulator) is not { } home || Path.Combine(home, "retroarch.cfg") is var file && !File.Exists(file)) return null;
        // One look at the file for all of them. The first one of a name counts, as in RetroArch.
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(file, Encoding.UTF8))
            if (Wanted().Match(line) is { Success: true } one) values.TryAdd(one.Groups[1].Value, one.Groups[2].Value);
        var own = Path.GetDirectoryName(emulator.Program)!;
        string Folder(string name, string standard) => values.GetValueOrDefault(name) is { Length: > 0 } value && value != "default"
            ? value[0] == ':' ? Path.GetFullPath(Path.Combine(own, value[1..].Replace('\\', '/').TrimStart('/'))) : Path.GetFullPath(Path.Combine(home, value)) : Path.Combine(own, standard);
        return new(home, values.GetValueOrDefault("video_shader_enable") != "true", values.GetValueOrDefault("video_driver"), Folder("video_shader_dir", "shaders"), Folder("rgui_config_directory", "config"),
            Folder("libretro_info_path", "info"), values.GetValueOrDefault("input_overlay_enable") == "true" && values.GetValueOrDefault("input_overlay") is { Length: > 0 },
            values.GetValueOrDefault("video_scale_integer") == "true");
    }

    [GeneratedRegex(@"^\s*(video_shader_enable|video_driver|video_shader_dir|rgui_config_directory|libretro_info_path|input_overlay_enable|input_overlay|video_scale_integer)\s*=\s*""?([^""]*)""?\s*$")] private static partial Regex Wanted();
    [GeneratedRegex(@"^\s*corename\s*=\s*""([^""]+)""", RegexOptions.Multiline)] private static partial Regex CoreName();
}
