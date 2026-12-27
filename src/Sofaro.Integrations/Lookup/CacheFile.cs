using System.Text.Encodings.Web;
using System.Text.Json;

namespace Sofaro.Integrations.Lookup;

// Files that only save work. Everything in them can be fetched again, so a damaged one counts as empty.
internal static class CacheFile
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static T? Read<T>(string path) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    internal static void Write<T>(string path, T content) => Write(path, JsonSerializer.SerializeToUtf8Bytes(content, Options));

    // First whole under another name, then moved: nobody ever sees half a file.
    internal static void Write(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + ".part";
        try
        {
            WriteThrough(part, content);
            File.Move(part, path, true);
        }
        finally { Remove(part); }
    }

    internal static void WriteThrough(string path, byte[] content)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        file.Write(content);
        file.Flush(true);
    }

    internal static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
