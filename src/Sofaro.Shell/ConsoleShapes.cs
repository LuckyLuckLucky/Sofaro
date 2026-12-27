using Godot;
using Sofaro.Core;
using static Sofaro.Shell.ConsoleLook;

namespace Sofaro.Shell;

// Our own consoles, for everybody who has no model of one. All measures are those of the real thing in centimetres, x to the right, y up and
// z to the player, and Fit makes them as large as a model. No logo and no name of a maker is on them.
internal static class ConsoleShapes
{
    // By the names of Consoles.File.
    private static readonly Dictionary<string, Action<Parts>> Known = new(StringComparer.Ordinal)
    {
        ["switch2"] = Switch2, ["3ds"] = Fold, ["gba"] = Advance, ["virtualboy"] = Visor, ["xsx"] = Tower, ["arcade"] = Arcade, ["mobile"] = Phone,
        ["gg"] = GameGear, ["32x"] = Mushroom, ["segacd"] = Tray, ["lynx"] = Lynx, [Consoles.File("Atari 2600")] = Wood, ["jaguar"] = Cat, ["pcengine"] = Card, ["supergrafx"] = Engine,
        ["neogeopocket"] = part => Pocket(part, PocketGrey), ["neogeopocketcolor"] = part => Pocket(part, PocketBlue),
        ["wonderswan"] = part => Swan(part, White), ["wonderswancolor"] = part => Swan(part, SwanViolet),
        ["intellivision"] = Discs, ["odyssey2"] = Flat, ["zxspectrum"] = Rubber,
        ["amiga"] = Grown, ["atarist"] = Grown, ["msx"] = Slot, ["msx2"] = Slot, ["commodore64"] = Bread, ["vic20"] = Bread
    };

    internal static IEnumerable<string> All => Known.Keys;

    // Null: there is none of ours, and a game of the console stands there.
    internal static OwnShape? Of(string key)
    {
        if (!Known.TryGetValue(key, out var make)) return null;
        var part = new Parts();
        make(part);
        return part.Fit();
    }

    private static void Grown(Parts part) => Keys(part, 47, 24, 6, AmigaShell, AmigaKey, AmigaSide, 17, numbers: true);
    private static void Slot(Parts part) => Keys(part, 40, 24, 6, Coal, Grey, MsxSide, 16, slot: true);
    private static void Bread(Parts part) => Keys(part, 40.4f, 20.4f, 7.5f, BreadShell, BreadKey, BreadSide, 16, side: true);

    // A controller, for the settings. Like most of them and like none: no maker's mark, and no colours of one on its buttons.
    internal static OwnShape Pad()
    {
        var part = new Parts();
        part.Box(14.6f, 4.8f, 3.2f, 1.5f, 0, 7.4f, 0, PocketGrey);
        part.Box(9.6f, 6.0f, 3.1f, 1.4f, 0, 6.6f, 0, PocketGrey);
        foreach (int side in new[] { -1, 1 })
        {
            part.Place = new(new Basis(Vector3.Back, Mathf.DegToRad(side * 17)), new(side * 5.9f, 4.3f, -.1f));
            part.Box(4.1f, 8.8f, 3.5f, 1.7f, 0, 0, 0, PocketGrey);
            part.Place = Transform3D.Identity;
            part.Box(4.4f, 1.1f, 2.2f, .5f, side * 4.7f, 9.75f, -.4f, Coal);
            part.Box(.9f, .42f, .2f, .09f, side * 1.5f, 7.7f, 1.62f, Coal);
        }
        part.Button(.62f, .16f, 0, 8.7f, 1.56f, White);
        part.Stick(1.05f, -4.9f, 7.7f, 1.6f, Black, Deep);
        part.Stick(1.05f, 2.5f, 5.1f, 1.6f, Black, Deep);
        part.Lathe(-2.5f, 5.1f, 1.55f, Grey, (1.45f, 0), (1.4f, .06f), (0, .03f));
        part.Cross(2.1f, .3f, -2.5f, 5.1f, 1.58f, Coal);
        part.Four(.52f, 1.12f, 4.9f, 7.7f, 1.6f, Coal);
        return part.Fit();
    }

    // What all of them are put together from.
    private sealed class Parts
    {
        private readonly CaseMesh.Builder build = new();
        private OwnScreen? screen;
        internal float Tilt { get; set; } // Towards the player.
        internal float Turn { get; set; } // To the side, for those that show something there.

        internal Transform3D Place { get => build.Place; set => build.Place = value; }

        internal void Box(float w, float h, float d, float r, float x, float y, float z, Color colour, int steps = 3) => build.Round(new(w, h, d), r, new(x, y, z), colour, steps);
        internal void Button(float radius, float high, float x, float y, float z, Color colour) => build.Button(radius, high, new(x, y, z), colour);
        internal void Lathe(float x, float y, float z, Color colour, params ReadOnlySpan<(float, float)> line) => build.Lathe(new(x, y, z), colour, 32, line);
        internal void Side(float width, float middle, Color colour, params ReadOnlySpan<Vector2> outline) => build.Side(outline, width, middle, colour);

        // A cross for the thumb.
        internal void Cross(float size, float high, float x, float y, float z, Color colour)
        {
            Box(size, size * .34f, high, size * .05f, x, y, z + high / 2, colour);
            Box(size * .34f, size, high + size * .02f, size * .05f, x, y, z + high / 2, colour); // Never two faces in one plane.
        }

        // A stick with a hollow top, on its ring.
        internal void Stick(float radius, float x, float y, float z, Color colour, Color ring)
        {
            Lathe(x, y, z, ring, (radius * 1.22f, 0), (radius * 1.16f, radius * .16f), (radius * .8f, radius * .16f));
            Lathe(x, y, z, colour, (radius * .5f, 0), (radius * .5f, radius * .5f), (radius, radius * .62f), (radius, radius * .8f), (radius * .86f, radius * .9f), (radius * .7f, radius * .78f), (0, radius * .74f));
        }

        // Four buttons around a middle: right, below, left, above.
        internal void Four(float radius, float away, float x, float y, float z, params ReadOnlySpan<Color> colours)
        {
            for (int i = 0; i < 4; i++)
            {
                var (sin, cos) = MathF.SinCos(-i * MathF.PI / 2);
                Button(radius, radius * .4f, x + cos * away, y + sin * away, z, colours[i % colours.Length]);
            }
        }

        // The black glass, and on it the picture of the game.
        internal void Screen(float w, float h, float x, float y, float z) => screen = new(new(w, h), Place * new Transform3D(Basis.Identity, new(x, y, z)));

        internal OwnShape Fit()
        {
            var mesh = build.Mesh();
            var size = (new Transform3D(OwnShape.Turned(Tilt, Turn), Vector3.Zero) * mesh.GetAabb()).Size;
            var made = OwnShape.Of(mesh, OwnShape.Turned(Tilt, Turn), Math.Min(Look.ModelHeight / size.Y, Look.ModelWidth / Math.Max(size.X, size.Z)), screen);
            // It turns around its middle, also when it has something at one side only.
            var middle = (made.Stands * mesh.GetAabb()).GetCenter();
            return made with { Stands = made.Stands.Translated(new(-middle.X, 0, -middle.Z)) };
        }
    }

    // A place that is tilted: at the point, and leaning back by so many degrees.
    private static Transform3D Leaning(float back, float x, float y, float z) => new(new Basis(Vector3.Right, Mathf.DegToRad(-back)), new(x, y, z));

    private static void Switch2(Parts part)
    {
        part.Box(19.9f, 11.5f, 1.3f, .35f, 0, 5.8f, 0, Black);
        part.Box(19.3f, 11.0f, .1f, .04f, 0, 5.8f, .64f, Deep);
        part.Screen(17.4f, 9.8f, 0, 5.8f, .70f);
        foreach (int side in new[] { -1, 1 })
        {
            var light = side < 0 ? Blue : Orange;
            // The coloured seam between the screen and the grip.
            part.Box(.35f, 11.3f, 1.2f, .1f, side * 9.95f, 5.8f, 0, light);
            part.Box(3.6f, 11.6f, 1.45f, .7f, side * 11.85f, 5.8f, 0, Coal);
            part.Box(1.8f, 11.56f, 1.39f, .3f, side * 10.95f, 5.8f, 0, Coal);
            part.Box(2.9f, .5f, 1.1f, .22f, side * 11.8f, 11.55f, -.1f, Black);
            part.Stick(.82f, side * 11.75f, side < 0 ? 8.5f : 5.1f, .72f, Black, light);
            part.Four(.40f, .95f, side * 11.75f, side < 0 ? 5.1f : 8.5f, .72f, Grey);
            part.Box(.6f, .16f, .16f, .05f, side * 10.9f, 10.5f, .76f, Grey);
            if (side > 0) part.Box(.16f, .6f, .16f, .05f, side * 10.9f, 10.5f, .76f, Grey);
            part.Button(.3f, .12f, side * 11.1f, 2.9f, .72f, Grey);
        }
        part.Box(.55f, .55f, .16f, .08f, 11.1f, 1.8f, .76f, Grey);
    }

    // Two halves with a hinge. The lower one leans far back, the upper one looks at the player.
    private static void Fold(Parts part)
    {
        part.Place = Leaning(52, 0, 0, 4.6f);
        part.Box(13.4f, 7.5f, 1.15f, .5f, 0, 3.75f, 0, FoldShell);
        part.Box(12.7f, 6.8f, .1f, .04f, 0, 3.75f, .56f, FoldInside);
        part.Box(6.9f, 5.3f, .08f, .03f, 0, 4.25f, .62f, Deep);
        part.Box(6.1f, 4.5f, .04f, .01f, 0, 4.25f, .66f, FoldGlass);
        part.Stick(.78f, -5.0f, 5.35f, .6f, Silver, Deep);
        part.Cross(1.8f, .22f, -5.0f, 2.6f, .6f, Silver);
        part.Four(.40f, .88f, 5.0f, 5.2f, .6f, Silver);
        for (int i = -1; i < 2; i++) part.Box(1.7f, .5f, .14f, .06f, i * 2.0f, 1.0f, .66f, Grey);
        part.Button(.26f, .1f, 5.0f, 2.2f, .6f, Silver);
        // The hinge, and the upper half that stands on it.
        var hinge = part.Place * new Vector3(0, 7.45f, .1f);
        part.Place = Transform3D.Identity;
        part.Box(12.2f, 1.15f, 1.15f, .55f, hinge.X, hinge.Y, hinge.Z, FoldInside);
        part.Place = Leaning(3, hinge.X, hinge.Y, hinge.Z);
        part.Box(13.4f, 7.5f, .95f, .42f, 0, 4.1f, -.1f, FoldShell);
        part.Box(12.7f, 6.8f, .1f, .04f, 0, 4.1f, .37f, FoldInside);
        part.Box(8.6f, 5.3f, .08f, .03f, 0, 4.0f, .42f, Deep);
        part.Screen(7.9f, 4.74f, 0, 4.0f, .47f);
        part.Button(.17f, .05f, 0, 7.05f, .42f, Deep);
        foreach (int side in new[] { -1, 1 })
            for (int i = 0; i < 6; i++) part.Button(.13f, .03f, side * (5.1f + i % 2 * .55f), 3.5f + i / 2 * .5f, .42f, Deep);
        part.Box(.35f, 1.6f, .3f, .1f, 6.05f, 5.5f, .42f, Grey);
    }

    // Seen from the sofa the top of the tower would be hidden, and without it it is only a black box. So it lies, as it may.
    private static void Tower(Parts part)
    {
        part.Turn = -28;
        part.Box(29.4f, 15.1f, 15.1f, .35f, -.4f, 8.1f, 0, Coal);
        foreach (int side in new[] { -1, 1 }) part.Box(3, .6f, 11, .2f, side * 10, .3f, 0, Deep);
        // The slot for the disc and the two small buttons.
        part.Box(12.5f, .34f, .1f, .04f, -5.0f, 2.6f, 7.55f, Deep);
        part.Box(4.2f, .1f, .12f, .04f, -5.0f, 2.95f, 7.55f, Grey);
        part.Button(.26f, .12f, -12.6f, 2.6f, 7.55f, Grey);
        part.Button(.95f, .14f, 12.4f, 13.4f, 7.55f, White);
        part.Box(.55f, 1.3f, .1f, .04f, -12.6f, 13.2f, 7.55f, Deep);
        // The hollow end with its holes, green at the bottom.
        part.Place = new(new Basis(Vector3.Up, MathF.PI / 2), new(14.3f, 8.1f, 0));
        part.Lathe(0, 0, 0, Deep, (7.0f, 0), (6.9f, .08f), (0, .04f));
        for (int x = -5; x <= 5; x++)
            for (int y = -5; y <= 5; y++)
                if (x * x + y * y < 29) part.Button(.44f, .12f, x * 1.2f, y * 1.2f, .05f, VentDark.Lerp(VentLight, Math.Clamp((x - y + 6) / 12f, 0, 1)));
        part.Place = Transform3D.Identity;
    }

    // The small ones that are held with both hands. All of them stand and look at the player.
    private static void GameGear(Parts part)
    {
        part.Box(20.9f, 11.3f, 3.4f, 1.6f, 0, 5.7f, 0, Black);
        part.Box(16, 11.0f, 3.5f, 1.2f, 0, 5.7f, 0, Black);
        part.Box(10.6f, 8.6f, .4f, .18f, 0, 6.1f, 1.72f, Deep);
        part.Screen(7.4f, 5.55f, 0, 6.5f, 1.94f);
        foreach (var (x, colour) in new[] { (-1.0f, Red), (0f, Green), (1.0f, Blue) }) part.Box(.8f, .16f, .1f, .04f, x, 2.7f, 1.92f, colour);
        part.Lathe(-7.9f, 6.2f, 1.7f, Coal, (1.95f, 0), (1.95f, .3f), (1.7f, .42f), (0, .22f));
        part.Cross(2.5f, .3f, -7.9f, 6.2f, 1.98f, Grey);
        part.Button(.85f, .4f, 7.1f, 5.2f, 1.7f, Grey);
        part.Button(.85f, .4f, 8.8f, 6.5f, 1.7f, Grey);
        part.Box(1.5f, .55f, .3f, .14f, 7.9f, 9.2f, 1.75f, Blue);
        for (int i = 0; i < 5; i++) part.Box(2.2f, .16f, .1f, .04f, -7.9f, 2.0f + i * .42f, 1.71f, Deep);
        part.Button(.16f, .1f, -6.7f, 9.6f, 1.7f, Red);
    }

    private static void Advance(Parts part)
    {
        part.Box(14.4f, 7.4f, 2.2f, 1.0f, 0, 4.0f, 0, AdvanceShell);
        part.Box(11, 8.2f, 2.3f, 1.0f, 0, 4.1f, 0, AdvanceShell);
        part.Box(8.2f, 6.0f, .3f, .12f, 0, 4.5f, 1.12f, Deep);
        part.Screen(6.3f, 4.2f, 0, 4.7f, 1.29f);
        part.Cross(1.9f, .3f, -5.6f, 4.9f, 1.08f, Grey);
        part.Button(.55f, .3f, 5.0f, 4.4f, 1.08f, Grey);
        part.Button(.55f, .3f, 6.2f, 5.3f, 1.08f, Grey);
        foreach (float y in new[] { 3.0f, 2.2f }) part.Button(.24f, .14f, -4.8f, y, 1.12f, Grey);
        for (int i = 0; i < 5; i++) part.Box(1.7f, .14f, .1f, .04f, 5.4f, 1.6f + i * .32f, 1.12f, Deep);
        foreach (int side in new[] { -1, 1 }) part.Box(3.0f, .6f, 1.6f, .28f, side * 5.2f, 7.65f, -.1f, Silver);
        part.Button(.12f, .06f, 4.6f, 6.6f, 1.12f, Green);
    }

    private static void Lynx(Parts part)
    {
        part.Box(23.5f, 9.6f, 3.6f, 1.5f, 0, 5.4f, 0, Coal);
        foreach (int side in new[] { -1, 1 }) part.Box(6.4f, 10.8f, 4.2f, 1.8f, side * 8.6f, 5.4f, 0, Coal);
        part.Box(10.8f, 7.6f, .4f, .16f, 0, 5.6f, 1.75f, Deep);
        part.Screen(8.6f, 5.4f, 0, 5.8f, 1.97f);
        part.Lathe(-8.4f, 6.4f, 2.0f, Deep, (1.9f, 0), (1.8f, .12f), (0, .06f));
        part.Cross(2.9f, .45f, -8.4f, 6.4f, 2.0f, Grey);
        foreach (var (x, y) in new[] { (7.6f, 8.6f), (9.4f, 7.7f), (7.6f, 2.2f), (9.4f, 3.1f) }) part.Button(.72f, .4f, x, y, 2.05f, Grey);
        for (int i = 0; i < 3; i++) part.Box(1.5f, .5f, .3f, .12f, 8.5f, 4.6f + i * .8f, 2.1f, i == 1 ? Orange : Grey);
        for (int i = 0; i < 4; i++) part.Box(2.4f, .16f, .1f, .04f, -8.4f, 2.0f + i * .45f, 2.1f, Deep);
        part.Box(8.6f, .14f, .1f, .04f, 0, 2.3f, 1.94f, Orange);
    }

    private static void Pocket(Parts part, Color shell)
    {
        part.Box(12.6f, 7.2f, 2.2f, 1.0f, 0, 3.7f, 0, shell);
        part.Box(6.4f, 6.0f, .3f, .12f, -.2f, 3.8f, 1.1f, Deep);
        part.Screen(4.9f, 4.6f, -.2f, 4.0f, 1.27f);
        part.Stick(.72f, -4.8f, 4.3f, 1.08f, Black, Deep);
        part.Button(.52f, .3f, 4.2f, 3.5f, 1.08f, Black);
        part.Button(.52f, .3f, 5.3f, 4.6f, 1.08f, Black);
        part.Box(.9f, .3f, .2f, .09f, 4.7f, 1.8f, 1.12f, Black);
        for (int i = 0; i < 3; i++) part.Box(1.4f, .1f, .08f, .03f, -4.8f, 1.5f + i * .28f, 1.09f, Deep);
    }

    private static void Swan(Parts part, Color shell)
    {
        part.Box(12.4f, 7.4f, 1.8f, .7f, 0, 3.8f, 0, shell);
        part.Box(8.0f, 5.2f, .3f, .12f, .1f, 4.3f, .88f, Deep);
        part.Screen(6.6f, 4.2f, .1f, 4.3f, 1.05f);
        part.Four(.32f, .58f, -4.95f, 5.4f, .88f, Grey);
        part.Four(.32f, .58f, -4.95f, 2.3f, .88f, Grey);
        part.Button(.45f, .26f, 4.6f, 1.05f, .88f, Red);
        part.Button(.45f, .26f, 5.4f, 2.1f, .88f, Red);
        part.Box(1.0f, .28f, .2f, .09f, 0, .95f, .9f, Grey);
        for (int i = 0; i < 4; i++) part.Box(.9f, .1f, .08f, .03f, 5.3f, 4.6f + i * .3f, .89f, Deep);
    }

    private static void Phone(Parts part)
    {
        part.Box(7.6f, 15.8f, .8f, .38f, 0, 7.9f, 0, Silver);
        part.Box(7.2f, 15.4f, .1f, .04f, 0, 7.9f, .39f, Deep);
        part.Screen(6.8f, 14.9f, 0, 7.9f, .45f);
        part.Box(1.7f, .42f, .03f, .012f, 0, 14.75f, .47f, Deep);
        part.Box(.12f, 1.8f, .3f, .05f, 3.82f, 10.8f, 0, Grey);
        foreach (float y in new[] { 11.6f, 10.2f }) part.Box(.12f, 1.1f, .3f, .05f, -3.82f, y, 0, Grey);
    }

    // The red one that one looks into, on its two legs.
    private static void Visor(Parts part)
    {
        part.Place = Leaning(4, 0, 17, 0);
        part.Box(24, 9.5f, 11, 2.2f, 0, 0, -3, VisorRed);
        part.Box(20, 10.6f, 9, 2.4f, 0, 0, -4, VisorRed);
        // The soft black part for the face, with its two glasses.
        part.Box(22.4f, 8.9f, 3, 1.2f, 0, 0, 3.6f, Black);
        part.Box(20.6f, 7.2f, 3, 1.4f, 0, 0, 4.6f, Coal);
        part.Box(18.2f, 5.4f, .5f, .2f, 0, 0, 6.0f, Deep);
        foreach (int side in new[] { -1, 1 }) part.Box(6.6f, 3.7f, .3f, .12f, side * 4.6f, 0, 6.3f, VisorGlass);
        part.Box(2.2f, 2.6f, 1.6f, .7f, 0, -2.2f, 5.9f, Coal);
        part.Box(5, 1, 4, .4f, 0, 5.3f, -3, Black);
        part.Place = Transform3D.Identity;
        part.Box(3.4f, 4, 3.4f, 1, 0, 11, -2.5f, Black);
        foreach (int side in new[] { -1, 1 })
        {
            // From the middle out to the foot.
            part.Place = new(new Basis(Vector3.Back, Mathf.DegToRad(side * 33)), new(side * 3.2f, 5.6f, -2.5f));
            part.Box(1.5f, 12.4f, 1.8f, .7f, 0, 0, 0, Black);
            part.Place = Transform3D.Identity;
            part.Box(2.2f, 1.2f, 17, .55f, side * 6.7f, .6f, -1, Black);
        }
    }

    private static void Wood(Parts part)
    {
        part.Tilt = 14;
        part.Side(34.6f, 0, Black, new(-11.5f, 0), new(-11.5f, 8.6f), new(-1.5f, 8.6f), new(11.5f, 4.6f), new(11.5f, 0));
        // The front of WoodLight, with a few darker lines.
        part.Box(34.2f, 3.9f, .5f, .15f, 0, 2.5f, 11.6f, WoodLight);
        foreach (var (y, x, w) in new[] { (3.6f, -3f, 26f), (2.9f, 5f, 22f), (2.1f, -6f, 20f), (1.4f, 3f, 27f) }) part.Box(w, .14f, .1f, .03f, x, y, 11.88f, WoodDark);
        // The ribs on the slope, and the panel with the six switches behind it.
        part.Place = Leaning(72.9f, 0, 6.6f, 5);
        for (int i = 0; i < 9; i++) part.Box(34.4f, .6f, .5f, .2f, 0, i * 1.4f - 5.7f, .1f, Coal);
        part.Place = Leaning(90, 0, 8.6f, -6.5f);
        part.Box(33.6f, 9.2f, .5f, .2f, 0, 0, .1f, Coal);
        part.Box(14, 3.6f, .3f, .1f, 0, .4f, .3f, Deep);
        for (int i = 0; i < 6; i++)
        {
            float x = i < 3 ? -14.6f + i * 2.9f : 8.8f + (i - 3) * 2.9f;
            part.Box(.9f, 2.6f, .2f, .08f, x, 0, .4f, Deep);
            part.Lathe(x, .6f, .4f, Silver, (.32f, 0), (.28f, 1.7f), (.4f, 2.1f), (0, 2.3f));
        }
        foreach (int side in new[] { -1, 1 }) part.Box(33.6f, .16f, .1f, .04f, 0, side * 4.3f, .36f, Orange);
        part.Place = Transform3D.Identity;
        part.Box(10.2f, 8.4f, 2, .3f, 0, 11.8f, -6.9f, Black);
        part.Box(9.0f, 5.6f, .2f, .08f, 0, 12.6f, -5.9f, Deep);
        part.Screen(8.6f, 5.2f, 0, 12.6f, -5.76f);
    }

    private static void Card(Parts part)
    {
        part.Tilt = 26;
        part.Box(13.8f, 3.4f, 13.8f, .5f, 0, 2, 0, White);
        part.Box(13.2f, .8f, 13.2f, .2f, 0, .4f, 0, Grey);
        part.Place = Leaning(90, 0, 3.7f, 0);
        // The way in for the card, and the card in it.
        part.Box(7.4f, 9.4f, .3f, .1f, 0, 1.4f, .02f, Silver);
        part.Box(6.2f, 5.6f, .3f, .1f, 0, 3.0f, .14f, Deep);
        part.Box(5.4f, 6.4f, .3f, .1f, 0, -.6f, .26f, White);
        part.Screen(5.0f, 5.0f, 0, -.9f, .43f);
        part.Box(2.6f, 1.0f, .5f, .15f, -4.9f, -5.2f, .1f, Grey);
        part.Box(1.1f, .8f, .5f, .15f, -5.5f, -5.2f, .4f, Red);
        for (int i = 0; i < 4; i++) part.Box(2.0f, .16f, .2f, .05f, 5.1f, 5.4f - i * .5f, .05f, Grey);
        part.Place = Transform3D.Identity;
        part.Button(1.0f, .2f, 4.4f, 1.9f, 6.85f, Grey);
        part.Button(.7f, .1f, 4.4f, 1.9f, 7.05f, Deep);
        part.Box(6.4f, .24f, .1f, .04f, -2.4f, 1.9f, 6.9f, Orange);
    }

    private static void Engine(Parts part)
    {
        part.Tilt = 22;
        part.Box(26, 3, 21, .7f, 0, 1.6f, 0, Grey);
        part.Box(20.4f, 2.6f, 19, .9f, 0, 3.6f, -.4f, Coal);
        // Like the block of an engine: two rows of ribs, and pipes from them to the front.
        foreach (int side in new[] { -1, 1 })
        {
            for (int i = 0; i < 7; i++) part.Box(3.4f, 1.6f, 1.3f, .4f, side * 11, 3.6f, -8.2f + i * 2.5f, Coal);
            part.Box(1.6f, 1.2f, 16, .5f, side * 7.9f, 5.0f, -.6f, Silver);
        }
        part.Place = Leaning(90, 0, 4.9f, 0);
        part.Box(11, 14, .7f, .3f, 0, 1, .1f, Grey);
        part.Box(6.2f, 6, .3f, .1f, 0, 4.2f, .42f, Deep);
        part.Box(5.4f, 7.4f, .3f, .1f, 0, .4f, .56f, White);
        part.Screen(5.0f, 5.6f, 0, -.2f, .73f);
        part.Place = Transform3D.Identity;
        part.Button(1.0f, .3f, 8.4f, 1.7f, 10.45f, Deep);
        part.Box(2.6f, 1, .4f, .15f, -8.4f, 1.7f, 10.5f, Red);
        part.Box(8, .24f, .1f, .04f, 0, 2.2f, 10.5f, Yellow);
    }

    private static void Cat(Parts part)
    {
        part.Tilt = 20;
        part.Side(26, 0, Black, new(-12, 0), new(-12, 5.6f), new(-6, 7), new(3, 6.4f), new(12, 2.6f), new(12, 0));
        foreach (int side in new[] { -1, 1 }) part.Box(1.6f, 4.8f, 22, .7f, side * 13.2f, 2.6f, 0, Black);
        // The round eye around the slot, and the red line below it.
        part.Place = Leaning(86, 0, 6.8f, -2.4f);
        part.Lathe(0, 0, 0, Coal, (8.6f, -1), (8.6f, .3f), (7.8f, .6f), (7.4f, .2f), (0, .2f));
        part.Box(12.6f, 2.6f, .5f, .2f, 0, .4f, .3f, Deep);
        part.Place = Leaning(67.1f, 0, 4.5f, 7.6f);
        part.Box(9, .5f, .3f, .1f, -6.4f, 1, .02f, Red);
        part.Button(.8f, .3f, 9.4f, 1, .02f, Red);
        part.Place = Transform3D.Identity;
        part.Box(11.2f, 8, 1.8f, .3f, 0, 10.4f, -2.8f, Black);
        part.Box(10, 5.6f, .2f, .08f, 0, 10.9f, -1.9f, Deep);
        part.Screen(9.6f, 5.2f, 0, 10.9f, -1.76f);
        foreach (int side in new[] { -1, 1 }) part.Box(4, 1, .3f, .1f, side * 5, 1.3f, 12, Deep);
    }

    // The body below it, for the two that were put onto another console.
    private static void Body(Parts part, float up)
    {
        part.Box(27, 4.4f, 20, 1.4f, 0, up + 2.4f, 0, Black);
        part.Box(27.4f, 1.4f, 20.4f, .6f, 0, up + 1.0f, 0, Coal);
        part.Place = Leaning(90, 0, up + 4.6f, -1.6f);
        part.Lathe(0, 0, 0, Coal, (8.2f, -.4f), (8.2f, .4f), (7.4f, .7f), (6.9f, .3f), (0, .3f));
        part.Place = Leaning(90, 0, up + 4.6f, 7.6f);
        part.Box(3, .9f, .5f, .2f, -10, 0, 0, Red);
        part.Box(2.4f, .9f, .5f, .2f, 10, 0, 0, White);
        part.Box(8, .2f, .1f, .04f, 0, 0, .02f, Silver);
        part.Place = Transform3D.Identity;
        foreach (int side in new[] { -1, 1 }) part.Box(3.4f, 1.3f, .3f, .1f, side * 4.4f, up + 1.9f, 10.05f, Deep);
    }

    private static void Cartridge(Parts part, float up, float z)
    {
        part.Box(11.4f, 7.2f, 1.9f, .4f, 0, up + 3.6f, z, Black);
        part.Box(9.8f, 5.0f, .2f, .08f, 0, up + 4.2f, z + .95f, Deep);
        part.Screen(9.4f, 4.6f, 0, up + 4.2f, z + 1.08f);
    }

    private static void Mushroom(Parts part)
    {
        part.Tilt = 14;
        Body(part, 0);
        part.Box(10.6f, 4.4f, 9, .8f, 0, 6.2f, -2.4f, Coal);
        part.Box(16.8f, 3.4f, 13.6f, 1.6f, 0, 9.2f, -2.4f, Black);
        part.Box(12.8f, .5f, 3.4f, .2f, 0, 11, -3.4f, Deep);
        part.Box(9, .3f, .2f, .06f, 0, 9.0f, 4.42f, Yellow);
        Cartridge(part, 11, -3.4f);
    }

    private static void Tray(Parts part)
    {
        part.Tilt = 14;
        part.Box(38, 4.4f, 21.6f, .9f, 4, 2.4f, 0, Coal);
        part.Box(37.4f, 1, 21, .3f, 4, .5f, 0, Deep);
        Body(part, 4.4f);
        // The lid with the disc below it, to the right of the console.
        part.Place = Leaning(90, 18.3f, 4.6f, 0);
        part.Box(8.4f, 19, .5f, .2f, 0, 0, .05f, Black);
        part.Box(6.6f, .3f, .2f, .06f, 0, -7.6f, .3f, Silver);
        part.Place = Transform3D.Identity;
        part.Box(6.4f, .3f, .2f, .06f, 17.6f, 2.6f, 10.8f, Red);
        part.Button(.3f, .1f, 13.4f, 2.6f, 10.8f, Green);
        Cartridge(part, 9.2f, -1.6f);
    }

    private static void Discs(Parts part)
    {
        part.Tilt = 24;
        part.Box(36, 6, 21, .8f, 0, 3.2f, 0, DiscBrown);
        part.Place = Leaning(90, 0, 6.2f, 0);
        part.Box(35, 5, .4f, .15f, 0, 7.2f, .06f, DiscGold);
        part.Box(12.4f, 11.6f, .4f, .15f, 0, -2.6f, .06f, Black);
        for (int i = 0; i < 9; i++) part.Box(11.6f, .5f, .3f, .1f, 0, 2.0f - i * 1.15f, .28f, Coal);
        foreach (int side in new[] { -1, 1 })
        {
            // Two controllers in their hollows: the keys above, the round plate below.
            part.Box(9.4f, 14.6f, .3f, .12f, side * 11.8f, -2.4f, .06f, Deep);
            part.Box(6.6f, 13.8f, .9f, .35f, side * 11.8f, -2.4f, .3f, Black);
            part.Box(5.2f, 6.6f, .3f, .1f, side * 11.8f, .6f, .7f, DiscGold);
            for (int i = 0; i < 12; i++) part.Box(1.2f, 1.1f, .3f, .1f, side * 11.8f + (i % 3 - 1) * 1.6f, 3.0f - i / 3 * 1.6f, .86f, Black, 1);
            part.Button(2.3f, .5f, side * 11.8f, -5.9f, .7f, DiscGold);
        }
        part.Place = Transform3D.Identity;
        part.Box(35.6f, .4f, .2f, .08f, 0, 4.4f, 10.5f, DiscGold);
        part.Box(7, 1.2f, .3f, .1f, 12, 2.4f, 10.5f, Deep);
    }

    private static void Flat(Parts part)
    {
        part.Tilt = 26;
        part.Side(38, 0, Black, new(-13, 0), new(-13, 8), new(-3, 8), new(-1, 5.4f), new(13, 3), new(13, 0));
        foreach (int side in new[] { -1, 1 }) part.Box(1.2f, 4, 26.4f, .5f, side * 19.4f, 2.2f, 0, Silver);
        // The keys are only printed on a smooth plate.
        part.Place = Leaning(80.3f, 0, 4.3f, 5.8f);
        part.Box(35.6f, 12.6f, .3f, .1f, 0, 0, 0, Silver);
        part.Box(34.8f, 11.8f, .3f, .1f, 0, 0, .06f, Coal);
        for (int row = 0; row < 5; row++)
            for (int i = 0; i < 10; i++)
                part.Box(2.7f, 1.6f, .1f, .04f, (i - 4.5f) * 3.35f, 4.4f - row * 2.2f, .22f, row == 0 ? Orange : i == 9 && row == 4 ? Red : Grey, 1);
        part.Place = Leaning(90, 0, 8, -8);
        part.Box(36, 8.6f, .3f, .1f, 0, 0, .02f, Coal);
        part.Box(12, 2.6f, .3f, .1f, 0, 0, .14f, Deep);
        part.Place = Transform3D.Identity;
        part.Box(10.4f, 8, 1.9f, .3f, 0, 11.6f, -8, Black);
        part.Box(9.2f, 5.6f, .2f, .08f, 0, 12.2f, -7.05f, Deep);
        part.Screen(8.8f, 5.2f, 0, 12.2f, -6.92f);
    }

    // A computer: a wedge with its keys. Extra are the wide keys at the sides.
    private static void Keys(Parts part, float w, float d, float h, Color shell, Color key, Color extra, int count, bool numbers = false, bool slot = false, bool side = false)
    {
        part.Tilt = 30;
        float front = 2.2f, half = d / 2, back = half - d * .38f; // Behind back the top is flat.
        part.Side(w, 0, shell, new(-half, 0), new(-half, h), new(-back, h), new(half, front), new(half, 0));
        float slope = Mathf.RadToDeg(MathF.Atan2(h - front, half + back)), length = new Vector2(h - front, half + back).Length();
        part.Place = Leaning(90 - slope, 0, (h + front) / 2, (half - back) / 2);
        float room = w * (numbers ? .72f : side ? .82f : .92f), left = -w / 2 + w * .04f, size = room / count, high = Math.Min(size, (length - 1.6f) / 5.2f);
        part.Box(room + .5f, high * 5 + .5f, .3f, .1f, left + room / 2, 0, .02f, shell.Darkened(.55f));
        void Key(float x, float y, float wide, Color colour) => part.Box(wide - .22f, high - .22f, 1.0f, .16f, x, y, .5f, colour, 2);
        for (int row = 0; row < 4; row++)
        {
            // Each row begins a little further to the right, with a wide key at both ends.
            float y = (2 - row) * high, first = size * (1 + row * .3f);
            int keys = count - 2 - (row > 1 ? 1 : 0);
            Key(left + first / 2, y, first, extra);
            for (int i = 0; i < keys; i++) Key(left + first + (i + .5f) * size, y, size, key);
            float rest = room - first - keys * size;
            if (rest > size * .3f) Key(left + room - rest / 2, y, rest, extra);
        }
        Key(left + room / 2, -2 * high, room * .5f, key);
        if (numbers)
            for (int row = 0; row < 5; row++)
                for (int i = 0; i < 4; i++) Key(w / 2 - w * .03f - (3.5f - i) * size * .98f, (2 - row) * high, size, i == 3 ? extra : key);
        if (side) for (int row = 0; row < 4; row++) Key(w / 2 - w * .055f, (2 - row * 1.1f) * high, size * 1.4f, extra);
        // Behind the keys: lines for the air, or the way in for a cartridge.
        part.Place = Leaning(90, 0, h, -(half + back) / 2);
        if (slot) part.Box(12, 2.4f, .4f, .15f, w * .24f, 0, .02f, Deep);
        for (int i = 0; i < (slot ? 9 : 16); i++) part.Box(.7f, d * .24f, .2f, .06f, (slot ? -w * .42f : -w * .30f) + i * 1.5f, 0, .02f, shell.Darkened(.5f), 1);
        part.Button(.3f, .15f, w * .44f, 0, 0, Red);
        if (!slot) return;
        part.Place = Transform3D.Identity;
        part.Box(10.8f, 6.4f, 1.8f, .3f, w * .24f, h + 3.0f, -(half + back) / 2, Black);
        part.Box(9.6f, 4.6f, .2f, .08f, w * .24f, h + 3.4f, -(half + back) / 2 + .9f, Deep);
        part.Screen(9.2f, 4.2f, w * .24f, h + 3.4f, -(half + back) / 2 + 1.03f);
    }

    // The small black one with keys of rubber.
    private static void Rubber(Parts part)
    {
        part.Tilt = 38;
        part.Box(23.3f, 2.4f, 14.4f, .7f, 0, 1.3f, 0, Black);
        part.Place = Leaning(90, 0, 2.5f, 0);
        part.Box(22.4f, 13.4f, .2f, .06f, 0, 0, .02f, Coal);
        for (int row = 0; row < 4; row++)
            for (int i = 0; i < 10; i++) part.Box(1.45f, 1.05f, .5f, .18f, (i - 4.5f) * 2.05f + (row - 1.5f) * .35f, 2.6f - row * 2.1f, .2f, RubberKey, 2);
        // Four stripes across the corner.
        var colours = new[] { Red, Yellow, Green, Blue };
        for (int i = 0; i < 4; i++)
        {
            part.Place = Leaning(90, 0, 2.5f, 0) * new Transform3D(new Basis(Vector3.Back, Mathf.DegToRad(-24)), new(7.9f + i * .62f, -5.2f, .13f));
            part.Box(.56f, 2.9f, .06f, .02f, 0, 0, 0, colours[i], 1);
        }
        part.Place = Transform3D.Identity;
    }

    private static void Arcade(Parts part)
    {
        part.Turn = -12;
        // Both sides as (front, up), and between them what is behind the screen.
        ReadOnlySpan<Vector2> outline = [new(-38, 0), new(-38, 178), new(20, 178), new(26, 158), new(10, 150), new(2, 106), new(34, 92), new(34, 78), new(24, 72), new(24, 0)];
        foreach (int to in new[] { -1, 1 })
        {
            part.Side(3, to * 32, CabinetSide, outline);
            part.Side(.6f, to * 33.6f, Yellow, new Vector2(-38, 60), new(-38, 72), new(24, 40), new(24, 28));
        }
        part.Box(61, 72, 56, 1, 0, 37, -8, CabinetInside);
        part.Box(61, 104, 30, 1, 0, 125, -22, CabinetInside);
        // The lit sign at the top.
        part.Place = Leaning(-17, 0, 168, 21.4f);
        part.Box(61, 19, 2, .6f, 0, 0, 0, Yellow);
        part.Box(56, 14, 1, .3f, 0, 0, 1, CabinetSign);
        part.Place = Transform3D.Identity;
        part.Box(61, 2, 30, .5f, 0, 157, 8, CabinetInside);
        // The screen in its frame, leaning back.
        part.Place = Leaning(10.3f, 0, 128, 3.5f);
        part.Box(61, 46, 3, .5f, 0, 0, -3.2f, CabinetInside);
        part.Box(53, 42, 2, .8f, 0, 0, -1.4f, Deep);
        part.Screen(48, 36, 0, 0, -.3f);
        // The panel for two players: a stick with a ball and six buttons for each.
        part.Place = Leaning(66, 0, 98.6f, 18.4f);
        part.Box(61, 35, 4, .8f, 0, 0, -1.6f, CabinetPanel);
        foreach (int player in new[] { -1, 1 })
        {
            float x = player < 0 ? -23 : 6;
            var colour = player < 0 ? Red : Blue;
            part.Lathe(x, 0, .4f, Silver, (3, 0), (3, .3f), (.7f, .3f), (.7f, 6));
            part.Lathe(x, 0, 6.4f, colour, (.7f, -.6f), (1.7f, .1f), (2.4f, 1.6f), (2.4f, 2.4f), (1.7f, 3.9f), (.9f, 4.5f), (0, 4.7f));
            for (int i = 0; i < 6; i++) part.Button(1.55f, 1, x + 7 + i % 3 * 4.4f, i / 3 * -4.8f + 2.6f + i % 3 * .7f, .4f, i < 3 ? colour : White);
        }
        part.Button(1.2f, .8f, -4, 11, .4f, White);
        part.Button(1.2f, .8f, 4, 11, .4f, White);
        part.Place = Transform3D.Identity;
        part.Box(61, 12, 3, .6f, 0, 84.5f, 33, CabinetInside);
        // The door for the coins.
        part.Box(30, 36, 2, .6f, 0, 40, 20.6f, Coal);
        foreach (int to in new[] { -1, 1 })
        {
            part.Box(8, 11, 1, .4f, to * 6.4f, 46, 21.8f, Deep);
            part.Box(4.6f, 4, 1, .3f, to * 6.4f, 47.5f, 22.4f, Red);
        }
        part.Box(12, 7, 1, .4f, 0, 30, 21.8f, Deep);
        part.Box(61, 6, 54, .4f, 0, 3, -6.6f, Deep);
    }
}
