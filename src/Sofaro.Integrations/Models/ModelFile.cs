using System.Buffers.Binary;
using System.Text.Json;

namespace Sofaro.Integrations.Models;

// What a model costs, read from its head without loading it.
public sealed record ModelCost(long Bytes, long Triangles, int Images);

// Looks at a .glb before the engine gets it. It comes from the internet, so everything it says about itself is only a claim.
public static class ModelFile
{
    public const long Largest = 64 * 1024 * 1024, MostTriangles = 500_000;
    private const int LargestText = 16 * 1024 * 1024, MostImages = 64, MostParts = 4000, MostNodes = 20_000;

    // Godot 4.8 cannot read these. Without them a model would come up empty.
    private static readonly string[] Unknown = ["KHR_draco_mesh_compression", "EXT_meshopt_compression", "KHR_meshopt_compression"];

    // Problem is a sentence for the log. Null: it can be loaded.
    public static (ModelCost? Cost, string? Problem) Check(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > Largest) return (null, $"it is larger than {Largest / 1024 / 1024} MB");
            Span<byte> head = stackalloc byte[20];
            if (stream.ReadAtLeast(head, 20, false) < 20 || !head[..4].SequenceEqual("glTF"u8)) return (null, "it is no .glb file");
            if (BinaryPrimitives.ReadUInt32LittleEndian(head[4..]) != 2) return (null, "it is not version 2 of glTF");
            if (BinaryPrimitives.ReadUInt32LittleEndian(head[8..]) != stream.Length) return (null, "it is not complete");
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(head[12..]);
            if (!head[16..].SequenceEqual("JSON"u8) || length > LargestText || length > stream.Length - 20) return (null, "its beginning is damaged");
            var text = new byte[length];
            stream.ReadExactly(text);
            using var json = JsonDocument.Parse(text);
            return Check(json.RootElement, stream.Length);
        }
        // Text with half a sign in it is only found when it is asked for.
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return (null, "its beginning is damaged"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (null, "it cannot be read"); }
    }

    private static (ModelCost?, string?) Check(JsonElement root, long bytes)
    {
        if (root.ValueKind != JsonValueKind.Object) return (null, "its beginning is damaged");
        foreach (var one in List(root, "extensionsRequired"))
            if (one.ValueKind == JsonValueKind.String && Unknown.Contains(one.GetString())) return (null, $"it needs {one.GetString()}");
        // Everything has to lie in the file itself. An address could lead to any other file of this PC.
        foreach (var one in List(root, "buffers").Concat(List(root, "images")))
            if (one.ValueKind != JsonValueKind.Object || one.TryGetProperty("uri", out var uri) && !(uri.ValueKind == JsonValueKind.String && uri.GetString()!.StartsWith("data:", StringComparison.Ordinal)))
                return (null, "a part of it lies in another file");
        int images = List(root, "images").Count();
        if (images > MostImages) return (null, "it has too many pictures");
        // A list of numbers that lies nowhere is filled with zeros by the engine, as long as it says. Every number needs at least one byte of the file.
        long numbers = 0;
        foreach (var one in List(root, "accessors"))
        {
            long count = Number(one, "count") ?? 0;
            if (count < 0 || count > bytes || Number(one, "bufferView") == null || (numbers += count) > bytes) return (null, "it promises more than it holds");
        }
        long[] counts = [.. List(root, "accessors").Select(one => Number(one, "count") ?? 0)];
        long[] meshes = [.. List(root, "meshes").Select(mesh => List(mesh, "primitives").Sum(part =>
        {
            long? values = Number(part, "indices") ?? (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("attributes", out var names) ? Number(names, "POSITION") : null);
            return values is >= 0 and var at && at < counts.Length ? counts[at] / 3 : 0;
        }))];
        // The engine reads every mesh, also one that stands nowhere. And one can stand in many places.
        if (meshes.Length > MostParts || meshes.Sum() > MostTriangles || List(root, "nodes").Count() > MostNodes) return (null, "it has too many parts");
        long triangles = 0;
        int parts = 0;
        foreach (var node in List(root, "nodes"))
            if (Number(node, "mesh") is >= 0 and var at && at < meshes.Length)
            {
                triangles += meshes[at];
                parts++;
            }
        if (triangles == 0) return (null, "nothing in it can be seen");
        if (triangles > MostTriangles || parts > MostParts) return (null, $"it has {triangles} triangles in {parts} parts, that is too much");
        return (new(bytes, triangles, images), null);
    }

    private static IEnumerable<JsonElement> List(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static long? Number(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;
}
