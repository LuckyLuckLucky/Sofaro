namespace Sofaro.Integrations.Models;

// Where the game is seen on a model, in the measures of its file: its middle and its size. On a display it looks to the player. On the label of a
// cartridge that stands in a console it is turned: by 90 degrees it looks to the edge of the console that the player sees first. The tube
// of an arcade cabinet leans back.
public readonly record struct ModelDisplay(float X, float Y, float Z, float Width, float Height, float Turn = 0);

// A model that Sofaro has made itself and brings along.
// Lean: a console that lies flat is made with its top to the player, and leans back by so many degrees. At 90 it lies as on a table.
// Behind: the case of the game stands behind the console, and upright, however the console leans. A cartridge in it leans with it.
// Raised: so many millimetres higher than it is made, or the console would hide too much of the cover. Its foot stays just behind the console,
// or one would see what it stands on. Below 0: lower than it is made.
public sealed record OwnModel(ModelContent Content, ModelDisplay Display, float Lean = 0, bool Behind = false, float Raised = 0)
{
    // Whether a part belongs to that case. Least: where the part begins, on the way to the rear. The cover lies on the front of the case.
    public bool OfCase(float least) => Behind && least >= Display.Y - 1.5f;
}

// Only for a console the player has no model of: his own always wins.
public static class OwnModels
{
    // Decided by the owner on 2026-12-26: a console lies as it lies on a table. Only one that is too thin to be seen like that is tilted to the player,
    // and one whose game lies on its top.
    private const float Flat = 90, Thin = 68;

    // By the names of Consoles.File. In millimetres, the displays as large as the real ones.
    private static readonly Dictionary<string, (string File, ModelDisplay Display, float Lean)> Known = new(StringComparer.Ordinal)
    {
        ["gba"] = ("gba", new(0, 4.38f, 4.35f, 61.2f, 40.8f), 0),
        ["gg"] = ("gg", new(-2.81f, 14.12f, 10.45f, 65.0f, 48.8f), 0),
        ["neogeopocket"] = ("neogeopocket", new(.28f, 3.18f, 11.6f, 48.0f, 45.6f), 0), ["neogeopocketcolor"] = ("neogeopocketcolor", new(.28f, 3.18f, 11.6f, 48.0f, 45.6f), 0),
        ["switch2"] = ("switch2", new(0, .5f, 6.85f, 174.9f, 98.4f), 0),
        ["lynx"] = ("lynx", new(5.57f, 1.21f, 12.4f, 76.5f, 46.0f), 0),
        ["2600"] = ("2600", new(0, 48.5f, 58.26f, 59.0f, 43.0f, 90), Flat),
        ["arcade"] = ("arcade", new(0, 62.57f, 26.55f, 80.0f, 60.0f, -15.23f), 0),
        ["intellivision"] = ("intellivision", new(217.5f, 2, -17.55f, 32.4f, 59.4f), Thin),
        ["commodore64"] = ("c64", new(112, 116.7f, 103.9f, 100.0f, 50.0f, 90), Thin),
        ["nes"] = ("nes", new(14, 107.7f, 63.5f, 66.0f, 96.0f, 90), Flat),
        ["sms"] = ("mastersystem", new(55, 60.05f, 28.5f, 92.0f, 43.0f, 90), Flat),
        ["snes"] = ("snes", new(0, 15.05f, 53, 104.0f, 44.0f, 90), Flat),
        ["md"] = ("megadrive", new(36, 30.65f, 38.5f, 80.0f, 38.0f, 90), Flat),
        ["32x"] = ("32x", new(36, 30.65f, 93.5f, 80.0f, 38.0f, 90), Flat),
        ["segacd"] = ("megacd", new(0, 110.95f, 48.5f, 128.0f, 188.0f, 90), Flat),
        ["msx"] = ("msx", new(-29, 68.7f, 70.94f, 84.0f, 40.0f, 90), Thin),
        ["amiga"] = ("amiga", new(0, 166.1f, 137, 134.0f, 184.0f, 90), Thin),
        ["virtualboy"] = ("virtualboy", new(0, -81.5f, 71.2f, 89.0f, 123.0f), 0),
        ["gc"] = ("gamecube", new(0, 200.2f, 63.2f, 129.0f, 183.0f, 90), Flat),
        ["wii"] = ("wii", new(76, 0.3f, 59.35f, 129.0f, 183.0f), 0),
        ["psp"] = ("psp", new(0, 0, 8.9f, 95.2f, 54.0f), 0),
        ["vita"] = ("vita", new(0, 0, 7.95f, 110.7f, 62.7f), 0),
        ["ps2"] = ("ps2", new(107, -55.7f, 81.4f, 129.0f, 183.0f), 0),
        ["dc"] = ("dreamcast", new(6.4f, 200.45f, 58.5f, 118.0f, 118.0f, 90), Flat),
        ["saturn"] = ("saturn", new(6.4f, 231.65f, 67.5f, 123.0f, 190.0f, 90), Flat),
        ["ps3"] = ("ps3", new(0, 279.25f, 57.5f, 129.0f, 163.0f, 90), Flat),
        ["xbox"] = ("xbox", new(0, 263.65f, 62, 129.0f, 183.0f, 90), Flat),
        ["xone"] = ("xboxone", new(0, 278.65f, 54.5f, 129.0f, 163.0f, 90), Flat),
        ["ps4"] = ("ps4", new(0, 309.65f, 62.5f, 129.0f, 163.0f, 90), Flat),
        ["ps5"] = ("ps5", new(118, -115.7f, 98.85f, 129.0f, 163.0f), 0),
        ["neogeo"] = ("neogeo", new(0, 148.3f, 42.65f, 152.0f, 84.0f, 90), Flat),
        ["3do"] = ("3do", new(6.4f, 272.65f, 36, 118.0f, 118.0f, 90), Flat),
        ["7800"] = ("7800", new(0, 155.8f, 26.7f, 59.0f, 43.0f, 90), Flat),
        ["5200"] = ("5200", new(0, 203.3f, 29.31f, 92.0f, 76.0f, 90), Flat),
        ["colecovision"] = ("colecovision", new(87, 45.9f, 37, 66.0f, 70.0f, 90), Flat),
        ["vectrex"] = ("vectrex", new(0, 17.5f, 81.4f, 172.0f, 216.0f), 0),
        ["sg1000"] = ("sg1000", new(0, 125.8f, 33.81f, 73.0f, 67.0f, 90), Thin),
        ["pokemonmini"] = ("pokemonmini", new(-3, 11.3f, 6.5f, 27.4f, 19.2f), 0),
        ["n64"] = ("n64", new(0, 16.85f, 25, 92.0f, 40.0f, 90), Flat),
        ["pcengine"] = ("pcengine", new(0, -47, -5.5f, 48.0f, 45.0f), Thin),
        ["mobile"] = ("mobile", new(0, 0, 3.98f, 66.4f, 123.0f), 0),
        ["gbc"] = ("gbc", new(-0.09f, 33.72f, 4.55f, 44.0f, 40.0f), 0),
        ["gb"] = ("gb", new(-2.58f, 33f, 7.05f, 47.0f, 43.0f), 0),
        ["ds"] = ("ds", new(0, 33.2f, 0.55f, 61.4f, 46.1f), 0),
        ["3ds"] = ("3ds", new(0, 29.4f, 0.95f, 76.8f, 46.1f), 0),
        ["switch"] = ("switch", new(0, 0, 4.78f, 137.3f, 77.2f), 0),
        ["wonderswan"] = ("wonderswan", new(4.09f, 3.84f, 4.95f, 53.2f, 34.2f), 0),
        ["familycomputerdisksystem"] = ("disksystem", new(0, 234.25f, 82.25f, 77.5f, 63.75f, 90), Flat),
        ["neogeocd"] = ("neogeocd", new(6.4f, 272.65f, 36, 118.0f, 118.0f, 90), Flat),
        ["cdi"] = ("cdi", new(6.4f, 375.65f, 47, 118.0f, 118.0f, 90), Flat),
        ["amigacd32"] = ("amigacd32", new(6.4f, 207.65f, 41, 118.0f, 118.0f, 90), Flat),
        ["wonderswancolor"] = ("wonderswancolor", new(3.18f, 3.53f, 4.95f, 59.8f, 38.4f), 0),
        ["pcfx"] = ("pcfx", new(168.4f, -59.6f, 45.55f, 118.0f, 118.0f), 0),
        ["jaguar"] = ("jaguar", new(0, 71.25f, 15.23f, 84.0f, 51.0f, 90), Flat),
        ["supergrafx"] = ("supergrafx", new(0, 59.0f, -6.5f, 47.0f, 50.0f), Thin),
        ["odyssey2"] = ("odyssey2", new(-4.5f, 64.5f, 10.0f, 64.0f, 46.0f, 90), Flat),
        ["ps1"] = ("ps1", new(6.4f, 96.7f, 47.0f, 118.0f, 118.0f, 90), Flat),
        ["x360"] = ("xbox360", new(1.0f, 133.3f, 60.0f, 129.0f, 183.0f, 90), Flat),
        ["wiiu"] = ("wiiu", new(83, 2, 62.6f, 129.0f, 183.0f), 0),
        ["zxspectrum"] = ("zxspectrum", new(48.8f, 75.15f, 30.5f, 64.0f, 102.0f, 90), Thin),
        ["xsx"] = ("xboxseries", new(93, -68, 72.1f, 129.0f, 160.0f), 0)
    };

    // The objects of the main menu, by the key of their world. The game that was played last stands beside them in its case, runs on a screen or lies on a chip.
    private static readonly Dictionary<string, (string File, ModelDisplay Display, float Lean)> Worlds = new(StringComparer.Ordinal)
    {
        ["pc"] = ("pc", new(373, -135.5f, 46.65f, 129.0f, 183.0f), 0), ["emu"] = ("tv", new(-36.35f, -24.3f, -37, 322.1f, 241.6f), 0),
        ["recomp"] = ("chip", new(0, 0, 4.7f, 49.0f, 69.0f), 0),
        // No game is ever shown on these. The place for it lies inside, where nobody sees it.
        ["apps"] = ("screen", new(0, 0, -2, 20.0f, 20.0f), 0), ["speaker"] = ("speaker", new(0, 0, -99.8f, 40.0f, 40.0f), 0),
        ["controller"] = ("controller", new(0, 10, -18.8f, 20.0f, 20.0f), 0)
    };

    // The consoles with a case behind them, and by how much it is raised.
    private static readonly Dictionary<string, float> CaseBehind = new(StringComparer.Ordinal)
    {
        ["x360"] = 24, ["segacd"] = 51, ["gc"] = 17, ["cdi"] = 9, ["amiga"] = -14, ["dc"] = 16, ["xbox"] = 25, ["xone"] = 25, ["ps4"] = 17,
        ["amigacd32"] = 15, ["saturn"] = 26, ["familycomputerdisksystem"] = 0, ["commodore64"] = 0, ["ps3"] = 6, ["ps1"] = 9, ["zxspectrum"] = 12, ["nes"] = 0, ["3do"] = 16, ["neogeocd"] = 14
    };

    // On these the game runs: a real display that is lit. On all others it stands on the label of a cartridge, on a case or on a chip.
    private static readonly HashSet<string> Lit = new(StringComparer.Ordinal)
    {
        "gb", "gbc", "gba", "ds", "3ds", "switch", "switch2", "pokemonmini", "psp", "vita", "gg", "lynx", "neogeopocket", "neogeopocketcolor", "wonderswan", "wonderswancolor", "vectrex", "arcade"
    };
    public static bool Runs(ModelKind kind, string key) => kind == ModelKind.Console ? Lit.Contains(key) : key == "emu";

    public static IEnumerable<string> All => Known.Keys;
    public static IEnumerable<string> AllWorlds => Worlds.Keys;

    // Null: there is none. On a worker, it takes some milliseconds.
    public static OwnModel? Find(ModelKind kind, string key)
    {
        if (!(kind == ModelKind.Console ? Known : Worlds).TryGetValue(key, out var known) || !File.Exists(PlaceOf(known.File))) return null;
        using var stream = File.OpenRead(PlaceOf(known.File));
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return new(ModelContent.Of(data), known.Display, known.Lean, CaseBehind.ContainsKey(key), CaseBehind.GetValueOrDefault(key));
    }

    internal static Stream Open(string key) => File.OpenRead(PlaceOf(Known[key].File));

    // Beside the program, so only the model that is shown needs memory. A missing one leads to the simple shape.
    private static string PlaceOf(string file) => Path.Combine(Path.GetDirectoryName(typeof(OwnModels).Assembly.Location) ?? "", "models", file + ".glb");
}
