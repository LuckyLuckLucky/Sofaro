using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// The bodies of our own cases and cartridges. Each one is made once, all its parts are one mesh with colours at the corners,
// so ten cases on the shelf cost ten calls and one shader.
internal static class CaseMesh
{
    private static readonly Dictionary<CaseShape, ArrayMesh> made = [];

    // The front of the body, on which the cover lies.
    internal static float Front(CaseShape shape) => shape.Depth / 2 - shape.Sunk + (shape.Model != null ? 0 : shape.Form is CaseForm.Cartridge ? Plate : shape.Form is CaseForm.Card or CaseForm.Disk or CaseForm.Cassette ? .003f : 0);
    private const float Plate = .007f, Foot = .035f;

    internal static ArrayMesh Of(CaseShape shape)
    {
        if (made.TryGetValue(shape, out var mesh)) return mesh;
        var build = new Builder();
        var (w, h, d, body, label) = (shape.Width, shape.Height, shape.Depth, Look.Tint(shape.Plastic), shape.Label);
        Color dark = body.Darkened(.45f), deep = body.Darkened(.75f), light = body.Lightened(.12f);
        switch (shape.Form)
        {
            case CaseForm.Box:
                build.Block(new(w, h, d - Look.Lip), Vector3.Zero, body);
                build.Block(new(w - Look.Edge, h - Look.Edge, d), Vector3.Zero, body);
                break;
            case CaseForm.Jewel:
                build.Round(new(w, h, d), .012f, Vector3.Zero, body);
                // The black part that holds the disc, seen through the clear front at its left side.
                float strip = w / 2 + label.X - label.Width / 2 - .012f;
                build.Round(new(strip, h - .03f, .008f), .003f, new(-w / 2 + strip / 2 + .006f, 0, d / 2), deep);
                for (int i = 0; i < 9; i++) build.Round(new(strip * .5f, .010f, .006f), .002f, new(-w / 2 + strip / 2 + .006f, (i - 4) * h * .1f, d / 2 + .005f), body);
                break;
            case CaseForm.Cartridge:
                // A narrower foot, where the contacts are.
                build.Round(new(w * .78f, Foot * 2, d * .62f), .008f, new(0, -h / 2 + Foot, 0), deep);
                build.Round(new(w, h - Foot, d), Math.Min(.03f, d * .24f), new(0, Foot / 2, 0), body);
                build.Round(new(label.Width + .036f, label.Height + .036f, .02f), .006f, new(label.X, label.Y, d / 2 + Plate - .0105f), dark);
                float side = w / 2 - label.Width / 2 - Math.Abs(label.X);
                if (side >= .1f)
                    for (int i = 0; i < 6; i++)
                        foreach (int to in new[] { -1, 1 })
                            build.Round(new(side * .42f, .014f, .012f), .004f, new(to * (w / 2 - side * .48f), label.Y + (i - 2.5f) * label.Height * .13f, d / 2), dark);
                float top = h / 2 - label.Y - label.Height / 2, bottom = h / 2 + label.Y - label.Height / 2;
                if (top >= .2f) build.Round(new(w * .56f, .085f, .012f), .0055f, new(0, h / 2 - top / 2, d / 2), dark);
                if (bottom - Foot >= .1f)
                    foreach (int line in new[] { 0, 1, 2 }) build.Round(new(w * .5f, .010f, .010f), .003f, new(0, -h / 2 + Foot + (bottom - Foot) * (.3f + .2f * line), d / 2), dark);
                break;
            case CaseForm.Card:
                build.Round(new(w, h, d), d * .4f, Vector3.Zero, body);
                build.Round(new(w * .86f, .07f, .006f), .002f, new(0, -h / 2 + .07f, d / 2), deep);
                break;
            case CaseForm.Cassette:
                // The case is as high as the cover, and the cassette stands in it on its short side.
                float box = label.Height + .04f, over = h - box, up = h / 2 - over / 2;
                build.Round(new(w, box, d), .012f, new(0, -over / 2, 0), body);
                build.Round(new(.035f, box - .03f, .008f), .003f, new(-w / 2 + .022f, -over / 2, d / 2), deep);
                build.Round(new(w * .84f, over * 2, d * .62f), .02f, new(0, h / 2 - over, 0), Look.CassetteGrey);
                float front = d * .31f;
                build.Round(new(w * .62f, over * .8f, .008f), .003f, new(0, up - .01f, front), Look.CassetteLabel);
                build.Lathe(new(0, up - .01f, front + .003f), deep, 32, (.088f, 0), (.088f, .004f), (0, .004f));
                build.Lathe(new(0, up - .01f, front + .006f), Look.CassetteLabel, 32, (.062f, 0), (.062f, .006f), (.036f, .006f), (.036f, .001f));
                for (int i = 0; i < 6; i++)
                {
                    var (sin, cos) = MathF.SinCos(i * MathF.PI / 3);
                    build.Round(new(.014f, .014f, .012f), .003f, new(cos * .034f, up - .01f + sin * .034f, front + .006f), Look.CassetteLabel);
                }
                foreach (int to in new[] { -1, 1 }) build.Button(.016f, .006f, new(to * w * .37f, h / 2 - .045f, front), deep, 16);
                break;
            default:
                build.Round(new(w, h, d), .010f, Vector3.Zero, body);
                // The metal slide lies on the side where the label is not.
                float free = h / 2 - label.Height / 2 + Math.Abs(label.Y), way = label.Y <= 0 ? 1 : -1;
                build.Round(new(w * .5f, free - .05f, d + .010f), .003f, new(w * .06f, way * (h / 2 - (free - .05f) / 2 - .001f), 0), Look.StageMetal);
                build.Round(new(w * .11f, free - .13f, d + .013f), .002f, new(w * .18f, way * (h / 2 - free / 2), 0), deep);
                build.Round(new(label.Width + .02f, label.Height + .02f, .008f), .002f, new(label.X, label.Y, d / 2 - .002f), light);
                break;
        }
        return made[shape] = build.Mesh();
    }

    // Boxes with round edges. The colour stands at every corner, as the picture has it (sRGB).
    internal sealed class Builder
    {
        private readonly List<Vector3> places = [], normals = [];
        private readonly List<Color> colours = [];
        private readonly List<int> order = [];

        // Where the next parts go, for everything that is not straight.
        internal Transform3D Place { get; set; } = Transform3D.Identity;

        private void Add(Vector3 at, Vector3 normal, Color colour)
        {
            places.Add(Place * at);
            normals.Add((Place.Basis * normal).Normalized());
            colours.Add(colour);
        }

        private static readonly (Vector3 Out, Vector3 Up, Vector3 Right)[] Sides =
        [
            (Vector3.Right, Vector3.Up, Vector3.Forward), (Vector3.Left, Vector3.Up, Vector3.Back), (Vector3.Back, Vector3.Up, Vector3.Right),
            (Vector3.Forward, Vector3.Up, Vector3.Left), (Vector3.Up, Vector3.Forward, Vector3.Right), (Vector3.Down, Vector3.Back, Vector3.Right)
        ];

        internal void Block(Vector3 size, Vector3 at, Color colour) => Round(size, 0, at, colour, 0);

        internal void Round(Vector3 size, float radius, Vector3 at, Color colour, int steps = 3)
        {
            radius = Math.Min(radius, Math.Min(size.X, Math.Min(size.Y, size.Z)) / 2);
            var inner = size / 2 - Vector3.One * radius;
            int row = 2 * (steps + 1);
            foreach (var (way, up, right) in Sides)
            {
                int first = places.Count;
                for (int y = 0; y < row; y++)
                    for (int x = 0; x < row; x++)
                    {
                        var (across, bendX) = Step(x, steps);
                        var (high, bendY) = Step(y, steps);
                        var normal = (way + right * MathF.Tan(bendX * MathF.PI / 4) + up * MathF.Tan(bendY * MathF.PI / 4)).Normalized();
                        Add(at + (way + right * across + up * high) * inner + normal * radius, steps == 0 ? way : normal, colour);
                    }
                for (int y = 0; y < row - 1; y++)
                    for (int x = 0; x < row - 1; x++)
                    {
                        int a = first + y * row + x;
                        // Godot shows the side on which the corners go round clockwise.
                        order.AddRange([a, a + row, a + 1, a + 1, a + row, a + row + 1]);
                    }
            }
        }

        // Something round that looks to the front, like a button or a stick: a line of points (radius, height), turned around its middle.
        // It is closed at its last point when that one has the radius 0.
        internal void Lathe(Vector3 at, Color colour, int around, params ReadOnlySpan<(float Radius, float High)> line)
        {
            for (int i = 0; i + 1 < line.Length; i++)
            {
                var (a, b) = (line[i], line[i + 1]);
                var slope = new Vector2(b.High - a.High, a.Radius - b.Radius).Normalized(); // Out, front.
                int first = places.Count;
                for (int k = 0; k <= around; k++)
                {
                    float angle = MathF.Tau * k / around;
                    var way = new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0);
                    foreach (var (radius, high) in new[] { a, b }) Add(at + way * radius + Vector3.Back * high, way * slope.X + Vector3.Back * slope.Y, colour);
                }
                for (int k = 0; k < around; k++)
                {
                    int one = first + k * 2;
                    order.AddRange([one, one + 1, one + 2, one + 2, one + 1, one + 3]);
                }
            }
        }

        // A button: a flat top with a small edge.
        internal void Button(float radius, float high, Vector3 at, Color colour, int around = 24) =>
            Lathe(at, colour, around, (radius, 0), (radius, high * .7f), (radius * .88f, high), (0, high));

        // The outline of a side, as (front, up) and the way a clock goes seen from the right, pulled out to the width.
        internal void Side(ReadOnlySpan<Vector2> outline, float width, float middle, Color colour)
        {
            Vector3 Point(Vector2 p, float side) => new(middle + side * width / 2, p.Y, p.X);
            for (int i = 0; i < outline.Length; i++)
            {
                var (a, b) = (outline[i], outline[(i + 1) % outline.Length]);
                var normal = new Vector3(0, b.X - a.X, a.Y - b.Y).Normalized();
                int first = places.Count;
                foreach (var (p, side) in new[] { (a, -1f), (a, 1f), (b, -1f), (b, 1f) }) Add(Point(p, side), normal, colour);
                order.AddRange([first, first + 1, first + 2, first + 2, first + 1, first + 3]);
            }
            int[] faces = Geometry2D.TriangulatePolygon(outline.ToArray());
            foreach (int side in new[] { -1, 1 })
            {
                int first = places.Count;
                foreach (var p in outline) Add(Point(p, side), Vector3.Right * side, colour);
                for (int i = 0; i + 2 < faces.Length; i += 3)
                {
                    var (a, b, c) = (faces[i], faces[i + 1], faces[i + 2]);
                    bool clock = ((outline[b] - outline[a]).Cross(outline[c] - outline[a]) > 0) == (side > 0);
                    order.AddRange(clock ? [first + a, first + b, first + c] : [first + a, first + c, first + b]);
                }
            }
        }

        // First the bend on one end, then on the other. Between them lies the flat part.
        private static (float Place, float Bend) Step(int i, int steps) => steps == 0 ? (i == 0 ? -1 : 1, 0)
            : i <= steps ? (-1, -1 + i / (float)steps) : (1, (i - steps - 1) / (float)steps);

        internal ArrayMesh Mesh()
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Godot.Mesh.ArrayType.Max);
            arrays[(int)Godot.Mesh.ArrayType.Vertex] = places.ToArray();
            arrays[(int)Godot.Mesh.ArrayType.Normal] = normals.ToArray();
            arrays[(int)Godot.Mesh.ArrayType.Color] = colours.ToArray();
            arrays[(int)Godot.Mesh.ArrayType.Index] = order.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }
    }
}
