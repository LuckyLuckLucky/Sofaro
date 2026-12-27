namespace Sofaro.Core;

// Box: a case for a disc, with a spine. Jewel: a clear one for a CD. Cartridge: with grips. Card: thin and flat. Disk: for a computer.
// Cassette: in its case, and a piece of it looks out at the top.
public enum CaseForm { Box, Jewel, Cartridge, Card, Disk, Cassette }

// Where the cover lies on the front, from the middle of the case.
public readonly record struct CaseLabel(float X, float Y, float Width, float Height);

// One game as an object. All sizes belong to the room: a case of a DVD is 1.32 high. Depth is the whole one.
public sealed record CaseShape(CaseForm Form, float Width, float Height, float Depth, Rgb Plastic, CaseLabel Label)
{
    // Only these have a side that is wide enough for a title.
    public bool Spine => Form == CaseForm.Box;

    // How far the cover lies behind the foremost point, for example behind the stick of an arcade cabinet.
    public float Sunk { get; init; }

    // The name of our own model of it, made to these measures. Null: it is drawn from them.
    public string? Model { get; init; }

    // The model is painted in light grey, and Plastic is laid over it. So one file is the case of many consoles.
    public bool Coloured { get; init; }
}

// Our own shapes, drawn from nothing but measures. No logo and no name of a maker is on them, and nothing has to be downloaded.
public static class CaseShapes
{
    private const float Border = .034f, Edge = .012f;
    private static readonly Rgb Black = new(28, 28, 33), Clear = new(58, 60, 68);

    private static CaseShape Box(string model, float width, float height, float depth) =>
        new(CaseForm.Box, width, height, depth, Black, new(Edge / 2, 0, width - Border, height - Border)) { Model = model, Coloured = true };

    // One with a model of its own, whose cover lies where the label of the real one is.
    private static CaseShape Made(string model, float width, float height, float depth, Rgb plastic, CaseLabel label) =>
        new(CaseForm.Cartridge, width, height, depth, plastic, label) { Model = model };

    // The one that everything has without a shape of its own. It is the case of a DVD.
    public static readonly CaseShape Standard = Box("dvd", .96f, 1.32f, .12f);

    private static readonly CaseShape Flat = Box("bluray", .99f, 1.24f, .10f), Slim = Box("slim", .80f, 1.30f, .09f), Square = Box("square", 1.12f, 1.01f, .12f),
        Compact = new(CaseForm.Jewel, 1.14f, 1.02f, .085f, Clear, new(.045f, 0, .99f, .97f)) { Model = "jewel" },
        // In Europe the case of the PlayStation was thicker, for a manual in many languages, and that of the Dreamcast was blue as well.
        Thick = Compact with { Depth = .155f, Model = "thick" }, BlueThick = Thick with { Plastic = new(30, 62, 128), Model = "dreamcast" },
        // As high as that of a DVD. All covers of the Mega-CD are made for it.
        Tall = new(CaseForm.Jewel, .91f, 1.32f, .15f, Clear, new(.024f, 0, .812f, 1.27f)) { Model = "long" },
        Disk = new(CaseForm.Disk, 1.02f, 1.06f, .05f, new(38, 42, 52), new(0, -.13f, .84f, .70f)) { Model = "disk" },
        Cassette = new(CaseForm.Cassette, .78f, 1.30f, .16f, Clear, new(.02f, -.12f, .69f, 1.00f)) { Model = "cassette" };

    // The plastic of the cases as it was sold. White and clear ones are darker here, or the lamps would burn them out.
    private static readonly Rgb White = new(176, 177, 180), Smoke = new(118, 121, 128), Green = new(74, 142, 44), Blue = new(28, 78, 170), Sky = new(44, 142, 190), Red = new(178, 30, 34);

    // By the names of Consoles.File.
    private static readonly Dictionary<string, CaseShape> Known = new(StringComparer.Ordinal)
    {
        ["wii"] = Standard with { Plastic = White }, ["wiiu"] = Standard with { Plastic = Sky }, ["xbox"] = Standard with { Plastic = Green }, ["x360"] = Standard with { Plastic = Green },
        ["ps3"] = Flat with { Plastic = Smoke }, ["ps4"] = Flat with { Plastic = Blue }, ["ps5"] = Flat with { Plastic = Blue }, ["xone"] = Flat with { Plastic = Green }, ["xsx"] = Flat with { Plastic = Green },
        ["vita"] = Box("vita", .88f, 1.14f, .10f) with { Plastic = Blue }, ["switch"] = Slim with { Plastic = Smoke }, ["switch2"] = Slim with { Plastic = Red }, ["psp"] = Slim with { Plastic = White },
        ["ds"] = Square, ["3ds"] = Square with { Plastic = White },
        ["ps1"] = Thick, ["saturn"] = Tall, ["dc"] = BlueThick, ["segacd"] = Tall, ["pcenginecd"] = Compact, ["neogeocd"] = Compact, ["3do"] = Compact,
        ["jaguarcd"] = Compact, ["pcfx"] = Compact, ["cdi"] = Compact, ["amigacd32"] = Compact,
        // Never sold in a case. The flyer of the game lies on the tall tube of a cabinet.
        ["arcade"] = Made("arcade", .778f, 1.32f, .208f, new(24, 24, 30), new(0f, .052f, .577f, .813f)) with { Sunk = .072f },
        ["nes"] = Made("nes", 1.02f, 1.14f, .15f, new(122, 122, 128), new(.191f, .136f, .623f, .846f)),
        ["familycomputerdisksystem"] = new(CaseForm.Disk, .895f, 1.06f, .049f, new(196, 160, 40), new(0f, .17f, .73f, .601f)) { Model = "fds" },
        ["snes"] = Made("snes", 1.2f, .773f, .176f, new(128, 127, 132), new(0f, .123f, .842f, .506f)),
        ["n64"] = Made("n64", 1.19f, .759f, .191f, new(118, 118, 121), new(0f, -.031f, .739f, .581f)),
        ["virtualboy"] = Made("virtualboy", 1.08f, .926f, .112f, new(40, 40, 44), new(0f, .006f, .814f, .575f)),
        ["gb"] = Made("gb", .965f, 1.10f, .13f, new(142, 143, 146), new(0, -.076f, .758f, .653f)),
        ["gbc"] = Made("gbc", .965f, 1.1f, .13f, new(84, 90, 92), new(0f, -.076f, .758f, .653f)),
        ["gba"] = Made("gba", 1.186f, .72f, .166f, new(70, 71, 76), new(0f, -.046f, .924f, .445f)),
        ["pokemonmini"] = Made("pokemonmini", .785f, .969f, .131f, new(66, 74, 104), new(0f, .094f, .665f, .665f)),
        ["md"] = Made("md", 1.18f, .827f, .207f, new(26, 26, 30), new(0f, .097f, .9f, .56f)),
        ["32x"] = Made("32x", 1.18f, .85f, .201f, new(26, 26, 30), new(0f, .09f, .873f, .566f)),
        ["sms"] = Made("sms", 1.16f, .773f, .183f, new(30, 30, 34), new(0f, -.092f, .724f, .565f)),
        ["sg1000"] = Made("sg1000", .897f, 1.16f, .208f, new(29, 29, 33), new(0f, .186f, .799f, .733f)),
        ["gg"] = Made("gg", 1.05f, 1.034f, .142f, new(30, 30, 36), new(0f, .033f, .868f, .603f)),
        ["jaguar"] = Made("jaguar", 1.14f, .929f, .179f, new(26, 26, 30), new(0f, -.063f, .908f, .538f)),
        ["2600"] = Made("2600", .902f, 1.08f, .209f, new(26, 25, 25), new(0f, .011f, .757f, .902f)),
        ["5200"] = Made("5200", 1.1f, 1.022f, .196f, new(27, 26, 26), new(0f, .079f, .904f, .747f)),
        ["7800"] = Made("2600", .902f, 1.08f, .209f, new(26, 25, 25), new(0f, .011f, .757f, .902f)),
        ["neogeo"] = Made("neogeo", 1.188f, .906f, .175f, new(27, 27, 30), new(0f, .128f, .95f, .525f)),
        ["neogeopocket"] = Made("neogeopocket", .98f, .98f, .122f, new(84, 88, 102), new(0f, -.012f, .804f, .608f)),
        ["neogeopocketcolor"] = Made("neogeopocket", .98f, .98f, .122f, new(84, 88, 102), new(0f, -.012f, .804f, .608f)),
        ["wonderswan"] = Made("wonderswan", 1.12f, .733f, .11f, new(100, 102, 110), new(0f, .008f, .876f, .477f)),
        ["wonderswancolor"] = Made("wonderswan", 1.12f, .733f, .11f, new(100, 102, 110), new(0f, .008f, .876f, .477f)),
        ["colecovision"] = Made("colecovision", .945f, 1.139f, .204f, new(30, 30, 31), new(0f, .097f, .8f, .848f)),
        ["intellivision"] = Made("intellivision", 1.12f, .804f, .195f, new(34, 29, 27), new(0f, .043f, .804f, .523f)),
        ["vectrex"] = Made("vectrex", .868f, 1.14f, .204f, new(30, 30, 31), new(0f, .115f, .733f, .787f)),
        ["odyssey2"] = Made("odyssey2", .966f, 1.1f, .164f, new(28, 28, 30), new(0f, -.037f, .807f, .616f)),
        ["msx"] = Made("msx", 1.14f, .829f, .161f, new(32, 32, 36), new(0f, .053f, .829f, .576f)),
        ["msx2"] = Made("msx", 1.14f, .829f, .161f, new(32, 32, 36), new(0f, .053f, .829f, .576f)),
        ["pcengine"] = new(CaseForm.Card, .782f, 1.24f, .045f, new(190, 190, 186), new(0f, .22f, .695f, .681f)) { Model = "pcengine" },
        ["supergrafx"] = new(CaseForm.Card, .782f, 1.24f, .045f, new(190, 190, 186), new(0f, .22f, .695f, .681f)) { Model = "pcengine" },
        ["lynx"] = new(CaseForm.Card, 1.1f, .946f, .069f, new(44, 45, 50), new(0f, .012f, .965f, .618f)) { Model = "lynx" },
        ["amiga"] = Disk, ["atarist"] = Disk, ["dos"] = Disk, ["cpc"] = Disk, ["commodore64"] = Cassette, ["zxspectrum"] = Cassette, ["vic20"] = Cassette
    };

    public static CaseShape Of(string console) => Known.GetValueOrDefault(Consoles.File(console), Standard);

    public static IReadOnlyDictionary<string, CaseShape> All => Known;
}
