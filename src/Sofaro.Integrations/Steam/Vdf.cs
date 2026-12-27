using System.Text;

namespace Sofaro.Integrations.Steam;

// Valve's text format: "key" "value" or "key" { ... }. Keys ignore case and can appear twice.
// Only reading, and only what Steam itself writes: conditions like [$WIN32] are skipped.
// Steam can leave half a file behind, so anything incomplete is an error and never half a result.
internal sealed class Vdf
{
    private const int Deepest = 32, LongestFile = 8 * 1024 * 1024;

    public string? Value { get; private init; }
    public IReadOnlyList<(string Key, Vdf Node)> Children { get; private init; } = [];

    public Vdf? this[string key] =>
        Children.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)).Node;

    // Steam may be writing the file right now, so it must not be locked against it.
    public static Vdf Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > LongestFile) throw new InvalidDataException("Too large for a Steam file");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, throwOnInvalidBytes: true));
        try { return Parse(reader.ReadToEnd()); }
        catch (DecoderFallbackException e) { throw new InvalidDataException("Not UTF-8", e); }
    }

    // The result holds the outermost keys, normally one.
    public static Vdf Parse(string text)
    {
        int at = 0;
        var root = Block(text, ref at, 0);
        return root.Children.Count > 0 ? root : throw new InvalidDataException("Empty file");
    }

    private static Vdf Block(string text, ref int at, int depth)
    {
        if (depth > Deepest) throw new InvalidDataException("Nested too deeply");
        List<(string, Vdf)> children = [];
        while (true)
        {
            var key = Token(text, ref at, out bool quoted);
            if (key == null || (!quoted && key == "}"))
            {
                // The end of the file closes only the outermost level.
                if ((key == null) != (depth == 0)) throw new InvalidDataException("Unbalanced brackets");
                return new Vdf { Children = children };
            }
            if (!quoted && key == "{") throw new InvalidDataException("A block without a name");
            var value = Token(text, ref at, out quoted) ?? throw new InvalidDataException($"No value for {key}");
            if (!quoted && value == "}") throw new InvalidDataException($"No value for {key}");
            children.Add((key, !quoted && value == "{" ? Block(text, ref at, depth + 1) : new Vdf { Value = value }));
        }
    }

    private static string? Token(string text, ref int at, out bool quoted)
    {
        quoted = false;
        while (at < text.Length)
        {
            char c = text[at];
            if (char.IsWhiteSpace(c) || c == '\0' || c == '\uFEFF') at++;
            else if (c == '/' && at + 1 < text.Length && text[at + 1] == '/')
                while (at < text.Length && text[at] != '\n') at++;
            else if (c == '[')
            {
                int end = text.IndexOf(']', at);
                if (end < 0) throw new InvalidDataException("A condition without an end");
                at = end + 1;
            }
            else break;
        }
        if (at >= text.Length) return null;
        if (text[at] is '{' or '}') return text[at++].ToString();
        if (text[at] != '"')
        {
            int start = at;
            while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not ('{' or '}' or '"')) at++;
            return text[start..at];
        }
        quoted = true;
        var result = new StringBuilder();
        for (at++; at < text.Length; at++)
        {
            if (text[at] == '"')
            {
                at++;
                return result.ToString();
            }
            if (text[at] == '\\' && at + 1 < text.Length)
            {
                // Unknown escapes stay as they are.
                char next = text[at + 1];
                if (next is '\\' or '"' or 'n' or 't')
                {
                    result.Append(next switch { 'n' => '\n', 't' => '\t', _ => next });
                    at++;
                    continue;
                }
            }
            result.Append(text[at]);
        }
        throw new InvalidDataException("A text without an end");
    }
}
