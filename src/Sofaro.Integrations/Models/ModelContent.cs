using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sofaro.Integrations.Models;

// Which bytes of the file are the picture of a material. Null: it only has a colour.
// Scale and offset move it on the surface (KHR_texture_transform).
public readonly record struct ModelPicture(int Start, int Length)
{
    public (float X, float Y) Scale { get; init; } = (1, 1);
    public (float X, float Y) Offset { get; init; }
}

// A checked .glb in memory. Pictures: one for each material, in the order of the file. Only the one with its colours counts: the others
// (metal, bumps, dirt) cost memory, and each combination of them its own program of the graphics card.
// Bare is the same file without any picture, for the engine: it would unpack all of them, also those that nobody uses.
public sealed record ModelContent(byte[] Data, ModelPicture?[] Pictures)
{
    public byte[] Bare { get; private init; } = Data;

    // Throws InvalidDataException with a sentence for the log.
    public static ModelContent Read(string file)
    {
        if (ModelFile.Check(file).Problem is { } problem) throw new InvalidDataException(problem);
        return Of(File.ReadAllBytes(file));
    }

    internal static ModelContent Of(byte[] data)
    {
        try
        {
            int text = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12)), after = 20 + text;
            using var json = JsonDocument.Parse(data.AsMemory(20, text));
            // The second part of the file holds everything but the text. It begins after its length and its name.
            bool more = data.Length >= after + 8 && data.AsSpan(after + 4, 4).SequenceEqual("BIN\0"u8);
            int start = after + 8, length = more ? (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(after)), data.Length - start) : 0;
            var root = json.RootElement;
            var (textures, images, views) = (List(root, "textures"), List(root, "images"), List(root, "bufferViews"));
            return new(data, [.. List(root, "materials").Select(Picture)]) { Bare = WithoutPictures(data, text) };

            ModelPicture? Picture(JsonElement material)
            {
                if (Texture(material) is not { } info || Number(info, "index") is not { } at || At(textures, at) is not { } texture || At(images, Number(texture, "source")) is not { } image ||
                    At(views, Number(image, "bufferView")) is not { } view || Number(view, "buffer") != 0) return null;
                long from = Number(view, "byteOffset") ?? 0, size = Number(view, "byteLength") ?? 0;
                return from >= 0 && size > 0 && size <= length - from
                    ? new((int)(start + from), (int)size) { Scale = Pair(info, "scale", 1), Offset = Pair(info, "offset", 0) } : null;
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentException or OverflowException or InvalidOperationException) { throw new InvalidDataException("its beginning is damaged", error); }
    }

    // The colours of a material. Older files have them in an extension. A screen that shines has its picture only at the end.
    private static JsonElement? Texture(JsonElement material) => Of(Of(material, "pbrMetallicRoughness"), "baseColorTexture")
        ?? Of(Of(Of(material, "extensions"), "KHR_materials_pbrSpecularGlossiness"), "diffuseTexture") ?? Of(material, "emissiveTexture");

    private static (float, float) Pair(JsonElement info, string name, float otherwise) =>
        Of(Of(info, "extensions"), "KHR_texture_transform") is { } moved && List(moved, name) is [var x, var y] && x.ValueKind == JsonValueKind.Number && y.ValueKind == JsonValueKind.Number &&
        x.TryGetSingle(out float a) && y.TryGetSingle(out float b) && float.IsFinite(a) && float.IsFinite(b) ? (a, b) : (otherwise, otherwise);

    private static byte[] WithoutPictures(byte[] data, int text)
    {
        if (JsonNode.Parse(data.AsSpan(20, text)) is not JsonObject root) return data;
        foreach (var name in new[] { "images", "textures", "samplers", "animations" }) root.Remove(name);
        // Colours at the corners are hardly ever meant to be seen, and they would darken the whole model.
        foreach (var part in (root["meshes"] as JsonArray ?? []).SelectMany(mesh => mesh?["primitives"] as JsonArray ?? []))
            if (part?["attributes"] is JsonObject corners) foreach (var name in corners.Select(one => one.Key).Where(name => name.StartsWith("COLOR_", StringComparison.Ordinal)).ToArray()) corners.Remove(name);
        // The extension that moves pictures has nothing left to move, and an engine that lacks it may not refuse the file.
        foreach (var name in new[] { "extensionsRequired", "extensionsUsed" })
            if (root[name] is JsonArray list) root[name] = new JsonArray([.. list.Where(one => one?.GetValueKind() != JsonValueKind.String || one.GetValue<string>() != "KHR_texture_transform").Select(one => one?.DeepClone())]);
        if (root["extensionsRequired"] is JsonArray { Count: 0 }) root.Remove("extensionsRequired");
        if (root["materials"] is { } materials) Strip(materials);
        var bare = JsonSerializer.SerializeToUtf8Bytes(root);
        int room = (bare.Length + 3) / 4 * 4;
        var made = new byte[data.Length - text + room];
        data.AsSpan(0, 20).CopyTo(made);
        BinaryPrimitives.WriteUInt32LittleEndian(made.AsSpan(8), (uint)made.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(made.AsSpan(12), (uint)room);
        bare.CopyTo(made, 20);
        made.AsSpan(20 + bare.Length, room - bare.Length).Fill((byte)' ');
        data.AsSpan(20 + text).CopyTo(made.AsSpan(20 + room));
        return made;

        static void Strip(JsonNode node)
        {
            if (node is JsonObject one)
                foreach (var (name, value) in one.ToArray())
                    if (name.EndsWith("Texture", StringComparison.Ordinal)) one.Remove(name);
                    else if (value != null) Strip(value);
            if (node is JsonArray all) foreach (var value in all) if (value != null) Strip(value);
        }
    }

    private static JsonElement? Of(JsonElement? from, string name) =>
        from is { ValueKind: JsonValueKind.Object } one && one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static JsonElement[] List(JsonElement from, string name) =>
        from.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : [];

    private static JsonElement? At(JsonElement[] list, long? at) => at >= 0 && at < list.Length ? list[(int)at.Value] : null;

    private static long? Number(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;
}
