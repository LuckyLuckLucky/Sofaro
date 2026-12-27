using System.Buffers.Binary;
using System.Text.Json;

namespace Sofaro.Integrations.Models;

// A case or cartridge that Sofaro has made itself: one mesh and one small picture, so that ten of them on the shelf cost ten calls.
// In millimetres, its middle at 0, its front to the player. Order goes round clockwise, as Godot wants it.
public sealed record OwnCase(float[] Places, float[] Normals, float[] Sheet, int[] Order, byte[] Picture)
{
    // Width, height and depth.
    public (float X, float Y, float Z) Size { get; } = (Reach(Places, 0), Reach(Places, 1), Reach(Places, 2));

    private static float Reach(float[] places, int way)
    {
        float least = float.MaxValue, most = float.MinValue;
        for (int i = way; i < places.Length; i += 3) (least, most) = (Math.Min(least, places[i]), Math.Max(most, places[i]));
        return most - least;
    }
}

public static class OwnCases
{
    // Null: there is none, and the case is drawn from its measures. On a worker, it takes some milliseconds. Throws InvalidDataException with a sentence for the log.
    public static OwnCase? Read(string name)
    {
        var file = PlaceOf(name);
        return File.Exists(file) ? Of(File.ReadAllBytes(file)) : null;
    }

    // Beside the program, like the consoles.
    internal static string PlaceOf(string name) => Path.Combine(Path.GetDirectoryName(typeof(OwnCases).Assembly.Location) ?? "", "models", "cases", name + ".glb");

    internal static OwnCase Of(byte[] data)
    {
        try
        {
            int text = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12)), start = 28 + text;
            using var json = JsonDocument.Parse(data.AsMemory(20, text));
            var root = json.RootElement;
            var (lists, views) = (root.GetProperty("accessors"), root.GetProperty("bufferViews"));
            var meshes = root.GetProperty("meshes");
            if (meshes.GetArrayLength() != 1 || meshes[0].GetProperty("primitives").GetArrayLength() != 1) throw new InvalidDataException("a case has one part and one picture");
            var part = meshes[0].GetProperty("primitives")[0];
            var ways = part.GetProperty("attributes");
            var order = Whole(part.GetProperty("indices").GetInt32());
            for (int i = 0; i + 2 < order.Length; i += 3) (order[i + 1], order[i + 2]) = (order[i + 2], order[i + 1]);
            var made = new OwnCase(Numbers(ways.GetProperty("POSITION").GetInt32(), 3), Numbers(ways.GetProperty("NORMAL").GetInt32(), 3), Numbers(ways.GetProperty("TEXCOORD_0").GetInt32(), 2), order,
                Bytes(views[root.GetProperty("images")[0].GetProperty("bufferView").GetInt32()]).ToArray());
            int corners = made.Places.Length / 3;
            if (made.Normals.Length != corners * 3 || made.Sheet.Length != corners * 2 || order.Length % 3 != 0 || order.Any(i => i < 0 || i >= corners)) throw new InvalidDataException("its parts do not fit together");
            return made;

            float[] Numbers(int number, int each)
            {
                var (bytes, count) = List(number, 5126, each * 4);
                var all = new float[count * each];
                for (int i = 0; i < all.Length; i++) all[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Span[(i * 4)..]);
                return all;
            }

            int[] Whole(int number)
            {
                var (bytes, count) = List(number, 5125, 4);
                var all = new int[count];
                for (int i = 0; i < all.Length; i++) all[i] = BinaryPrimitives.ReadInt32LittleEndian(bytes.Span[(i * 4)..]);
                return all;
            }

            // Our own files have every list for itself, without gaps.
            (ReadOnlyMemory<byte> Bytes, int Count) List(int number, int kind, int size)
            {
                var list = lists[number];
                int count = list.GetProperty("count").GetInt32();
                var bytes = Bytes(views[list.GetProperty("bufferView").GetInt32()]);
                if (list.GetProperty("componentType").GetInt32() != kind || list.TryGetProperty("byteOffset", out var moved) && moved.GetInt32() != 0 || bytes.Length != (long)count * size) throw new InvalidDataException("it was not made with the kit of Sofaro");
                return (bytes, count);
            }

            ReadOnlyMemory<byte> Bytes(JsonElement view) => data.AsMemory(start + (view.TryGetProperty("byteOffset", out var from) ? from.GetInt32() : 0), view.GetProperty("byteLength").GetInt32());
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException) { throw new InvalidDataException("the file is damaged", error); }
    }
}
