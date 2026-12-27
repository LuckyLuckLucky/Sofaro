using System.Text;
using System.Text.Json;

namespace Sofaro.Integrations.Achievements;

// Reads the small text files games write. The game may be running, so nothing is ever locked against it.
internal static class SmallFile
{
    private const int Largest = 8 * 1024 * 1024;

    // False only when the file is there and cannot be used, then problems says why. Value stays null when there is no file.
    internal static bool Read<T>(string path, string name, Func<string, T> parse, List<string> problems, out T? value) where T : class
    {
        value = null;
        try
        {
            if (Text(path) is { } text) value = parse(text);
            return true;
        }
        catch (InvalidDataException error) { problems.Add($"{name} {error.Message}."); }
        // InvalidOperationException: a text in the JSON that is no valid Unicode.
        catch (Exception error) when (error is JsonException or InvalidOperationException) { problems.Add($"{name} is damaged."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problems.Add($"{name} could not be read."); }
        return false;
    }

    // Null when there is no such file.
    internal static string? Text(string path)
    {
        byte[] bytes;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > Largest) throw new InvalidDataException("is too large");
            bytes = new byte[file.Length];
            if (file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length || file.Length != bytes.Length)
                throw new InvalidDataException("is being written");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        var text = Decode(bytes);
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("is empty");
        // Windows leaves these behind when the power fails during writing.
        if (text.Contains('\0')) throw new InvalidDataException("is damaged");
        return text;
    }

    // What the code page 1252 of Windows has where Latin-1 has control characters, from 0x80 on. Five places are empty.
    private const string Windows = "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F" +
        "\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178";

    // Older programs do not write UTF-8 but the code page of Windows.
    internal static string Decode(byte[] bytes)
    {
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        int start = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException) { return string.Concat(Encoding.Latin1.GetString(bytes).Select(c => c is >= '\u0080' and <= '\u009F' ? Windows[c - 0x80] : c)); }
    }

    // The full path of a file inside the folder, or null. A list must never point elsewhere.
    internal static string? Inside(string folder, string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains(':') || Path.IsPathRooted(name)) return null;
        try
        {
            var path = Path.GetFullPath(Path.Combine(folder, name));
            return path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
        }
        // A name that no file can have.
        catch (Exception error) when (error is ArgumentException or IOException) { return null; }
    }
}
