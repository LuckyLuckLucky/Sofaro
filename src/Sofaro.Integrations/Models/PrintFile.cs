using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Sofaro.Integrations.Models;

/// <summary>Makes a .glb out of a file for a 3D printer (.stl as text or as numbers, .obj). Such a file has only a shape: it gets one colour, soft edges where
/// its surface is round, and fewer triangles when it has very many. After Lumen 1.5 (MeshFiles.cs). It comes from the internet, so nothing it says is
/// believed: every problem is an InvalidDataException with a sentence for the log.</summary>
public static class PrintFile
{
    public static readonly string[] Endings = [".stl", ".obj"];
    public static readonly Vector3 Grey = new(.62f, .62f, .64f);

    public const int MostTriangles = 1_500_000; // In the file.
    private const int Wanted = 60_000;          // On the stage.
    private const float Round = .77f;           // Two faces with less than about 40 degrees between them belong to one round surface.

    public static byte[] ToGlb(string file, Vector3? colour = null, CancellationToken stop = default)
    {
        var length = new FileInfo(file).Length;
        if (length > ModelFile.Largest) throw new InvalidDataException($"it is larger than {ModelFile.Largest / 1024 / 1024} MB");
        bool obj = Path.GetExtension(file).Equals(".obj", StringComparison.OrdinalIgnoreCase);
        var corners = obj ? Obj(file, stop) : Stl(File.ReadAllBytes(file), stop);
        // A printer builds upwards along z, and the stage looks for up along y.
        if (!obj) foreach (ref var one in CollectionsMarshal.AsSpan(corners)) one = new(one.X, one.Z, -one.Y);
        corners = Whole(corners);
        if (corners.Count == 0) throw new InvalidDataException("nothing in it can be seen");
        corners = Fewer(corners, Wanted, stop);
        return Write(corners, Normals(corners, stop), colour ?? Grey);
    }

    private static void More(List<Vector3> corners)
    {
        if (corners.Count > MostTriangles * 3L) throw new InvalidDataException($"it has more than {MostTriangles} triangles");
    }

    private static List<Vector3> Stl(byte[] data, CancellationToken stop)
    {
        // Some files made of numbers begin with "solid" too, so the length decides. A few programs write something behind the last triangle.
        if (data.Length >= 84 && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(80)) is var count && 84 + count * 50L is var whole
            && (whole == data.Length || whole < data.Length && !data.AsSpan(0, 5).SequenceEqual("solid"u8)))
        {
            if (count > MostTriangles) throw new InvalidDataException($"it has more than {MostTriangles} triangles");
            List<Vector3> corners = new((int)count * 3);
            for (int i = 0; i < count; i++)
                for (int k = 0, at = 84 + i * 50 + 12; k < 3; k++, at += 12)
                    corners.Add(new(BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at)), BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at + 4)), BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at + 8))));
            return corners;
        }
        if (!data.AsSpan(0, Math.Min(data.Length, 5)).SequenceEqual("solid"u8)) throw new InvalidDataException("it is no whole .stl file");
        List<Vector3> found = [];
        using var text = new StreamReader(new MemoryStream(data), Encoding.Latin1);
        while (text.ReadLine() is { } line)
        {
            var rest = line.AsSpan().Trim();
            if (!rest.StartsWith("vertex", StringComparison.OrdinalIgnoreCase)) continue;
            found.Add(Point(rest[6..]));
            if (found.Count % 30_000 != 0) continue;
            More(found);
            stop.ThrowIfCancellationRequested();
        }
        More(found);
        return found;
    }

    private static List<Vector3> Obj(string file, CancellationToken stop)
    {
        List<Vector3> points = [], corners = [];
        List<int> face = [];
        int lines = 0;
        foreach (var line in File.ReadLines(file, Encoding.Latin1))
        {
            if (++lines % 50_000 == 0) stop.ThrowIfCancellationRequested();
            var rest = line.AsSpan().Trim();
            if (rest.StartsWith("v ") || rest.StartsWith("v\t")) points.Add(Point(rest[1..]));
            else if (rest.StartsWith("f ") || rest.StartsWith("f\t"))
            {
                face.Clear();
                foreach (var part in rest[2..].SplitAny(' ', '\t'))
                {
                    var word = rest[2..][part];
                    if (word.IsEmpty) continue;
                    int slash = word.IndexOf('/');
                    if (!int.TryParse(slash < 0 ? word : word[..slash], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)) throw new InvalidDataException("one of its faces is damaged");
                    // Counted from 1, and backwards from the last point.
                    long at = number < 0 ? (long)points.Count + number : number - 1L;
                    if (at < 0 || at >= points.Count) throw new InvalidDataException("one of its faces has a corner that is not there");
                    face.Add((int)at);
                }
                for (int k = 1; k + 1 < face.Count; k++) corners.AddRange([points[face[0]], points[face[k]], points[face[k + 1]]]);
                More(corners);
            }
        }
        return corners;
    }

    // A number that cannot be read makes the whole triangle go, see Whole.
    private static Vector3 Point(ReadOnlySpan<char> text)
    {
        Span<float> values = [float.NaN, float.NaN, float.NaN];
        int at = 0;
        foreach (var part in text.SplitAny(' ', '\t'))
        {
            if (text[part].IsEmpty) continue;
            if (float.TryParse(text[part], NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) values[at] = value;
            if (++at == 3) break;
        }
        return new(values[0], values[1], values[2]);
    }

    // Without the triangles that have no surface or lie nowhere. Around 0 and with a size of 1, whatever the file measures in.
    private static List<Vector3> Whole(List<Vector3> corners)
    {
        List<Vector3> kept = new(corners.Count);
        Vector3 least = new(float.MaxValue), most = new(float.MinValue);
        for (int i = 0; i + 2 < corners.Count; i += 3)
        {
            var (a, b, c) = (corners[i], corners[i + 1], corners[i + 2]);
            // Far larger than any printer. Beyond that the numbers lose their places.
            if (!(Vector3.Abs(a) is var x && Vector3.Abs(b) is var y && Vector3.Abs(c) is var z && Vector3.Max(x, Vector3.Max(y, z)) is var far && far.X < 1e9f && far.Y < 1e9f && far.Z < 1e9f)
                || float.IsNaN(a.X + a.Y + a.Z + b.X + b.Y + b.Z + c.X + c.Y + c.Z) || a == b || b == c || a == c) continue;
            kept.AddRange([a, b, c]);
            least = Vector3.Min(least, Vector3.Min(a, Vector3.Min(b, c)));
            most = Vector3.Max(most, Vector3.Max(a, Vector3.Max(b, c)));
        }
        var size = most - least;
        float largest = Math.Max(size.X, Math.Max(size.Y, size.Z));
        if (kept.Count == 0 || !(largest > 0)) return [];
        var middle = (least + most) / 2;
        foreach (ref var one in CollectionsMarshal.AsSpan(kept)) one = (one - middle) / largest;
        return kept;
    }

    // Points that lie close together become one. The size of the cells is found by trying, always on the whole model.
    private static List<Vector3> Fewer(List<Vector3> corners, int wanted, CancellationToken stop)
    {
        if (corners.Count / 3 <= wanted) return corners;
        double cells = 220;
        List<Vector3> best = [];
        for (int round = 0; round < 5; round++)
        {
            stop.ThrowIfCancellationRequested();
            Dictionary<long, (Vector3 Sum, int Count)> middles = [];
            var keys = new long[corners.Count];
            for (int i = 0; i < corners.Count; i++)
            {
                var one = corners[i];
                // The model lies between -0.5 and 0.5, and cells is far below 2 to the 20.
                long key = (long)((one.X + 1) * cells) << 42 | (long)((one.Y + 1) * cells) << 21 | (long)((one.Z + 1) * cells);
                keys[i] = key;
                ref var middle = ref CollectionsMarshal.GetValueRefOrAddDefault(middles, key, out _);
                middle = (middle.Sum + one, middle.Count + 1);
            }
            List<Vector3> made = [];
            HashSet<(long, long, long)> seen = [];
            for (int i = 0; i + 2 < corners.Count; i += 3)
            {
                long a = keys[i], b = keys[i + 1], c = keys[i + 2];
                if (a == b || b == c || a == c) continue;
                // The same triangle, whichever corner it begins with. Turned the other way round it is another one: thin walls have two sides.
                if (!seen.Add(a < b && a < c ? (a, b, c) : b < c ? (b, c, a) : (c, a, b))) continue;
                foreach (long key in (ReadOnlySpan<long>)[a, b, c]) { var middle = middles[key]; made.Add(middle.Sum / middle.Count); }
            }
            int triangles = made.Count / 3;
            if (triangles <= wanted * 1.1 && triangles > best.Count / 3) best = made;
            if (triangles <= wanted * 1.1 && triangles >= wanted * .7) break;
            cells = Math.Clamp(cells * Math.Sqrt(wanted * .9 / Math.Max(triangles, 1)), 8, 4000);
        }
        return best.Count > 0 ? best : throw new InvalidDataException("it has too many triangles, and they cannot be made fewer");
    }

    // One for each corner: the middle of all faces around that point which lie nearly in the same direction. So a round part looks round and an edge stays one.
    private static Vector3[] Normals(List<Vector3> corners, CancellationToken stop)
    {
        var faces = new Vector3[corners.Count / 3]; // As long as twice the surface, so a large face counts more.
        Dictionary<Vector3, List<int>> around = [];
        for (int i = 0; i < faces.Length; i++)
        {
            faces[i] = Vector3.Cross(corners[i * 3 + 1] - corners[i * 3], corners[i * 3 + 2] - corners[i * 3]);
            for (int k = 0; k < 3; k++)
            {
                ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(around, corners[i * 3 + k], out _);
                (list ??= []).Add(i);
            }
        }
        stop.ThrowIfCancellationRequested();
        var normals = new Vector3[corners.Count];
        for (int i = 0; i < corners.Count; i++)
        {
            var own = Straight(faces[i / 3]);
            var sum = Vector3.Zero;
            // A point with very many faces is a fan or a trap. Its first ones say enough.
            foreach (int face in CollectionsMarshal.AsSpan(around[corners[i]])[..Math.Min(64, around[corners[i]].Count)]) if (Vector3.Dot(Straight(faces[face]), own) > Round) sum += faces[face];
            normals[i] = Straight(sum) is var smooth && smooth != Vector3.Zero ? smooth : own == Vector3.Zero ? Vector3.UnitY : own;
        }
        return normals;

        static Vector3 Straight(Vector3 one) => one.Length() is > 1e-20f and var length ? one / length : Vector3.Zero;
    }

    private static byte[] Write(List<Vector3> corners, Vector3[] normals, Vector3 colour)
    {
        Vector3 least = new(float.MaxValue), most = new(float.MinValue);
        foreach (var one in corners) (least, most) = (Vector3.Min(least, one), Vector3.Max(most, one));
        int part = corners.Count * 12;
        string List(Vector3 one) => string.Create(CultureInfo.InvariantCulture, $"[{one.X:R},{one.Y:R},{one.Z:R}]");
        var json = $$"""
            {"asset":{"version":"2.0","generator":"Sofaro"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
            "meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1},"material":0}]}],
            "materials":[{"pbrMetallicRoughness":{"baseColorFactor":{{List(colour)[..^1]}},1],"metallicFactor":0,"roughnessFactor":0.55},"doubleSided":true}],
            "accessors":[{"bufferView":0,"componentType":5126,"count":{{corners.Count}},"type":"VEC3","min":{{List(least)}},"max":{{List(most)}}},{"bufferView":1,"componentType":5126,"count":{{corners.Count}},"type":"VEC3"}],
            "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":{{part}}},{"buffer":0,"byteOffset":{{part}},"byteLength":{{part}}}],"buffers":[{"byteLength":{{part * 2}}}]}
            """;
        var text = Encoding.ASCII.GetBytes(json.PadRight((json.Length + 3) / 4 * 4));
        var data = new byte[20 + text.Length + 8 + part * 2];
        "glTF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), (uint)text.Length);
        "JSON"u8.CopyTo(data.AsSpan(16));
        text.CopyTo(data, 20);
        int at = 20 + text.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), (uint)part * 2);
        "BIN\0"u8.CopyTo(data.AsSpan(at + 4));
        MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(corners)).CopyTo(data.AsSpan(at + 8));
        MemoryMarshal.AsBytes(normals.AsSpan()).CopyTo(data.AsSpan(at + 8 + part));
        return data;
    }
}
