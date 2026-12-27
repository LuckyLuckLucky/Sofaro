using System.Text;

namespace Sofaro.Core;

/// <summary>Text from outside as the library can keep it. Windows allows file names that are no valid text, and SQLite stores another
/// sign for them. Then memory and file would differ, and the same folder would look new at every start.</summary>
public static class PlainText
{
    public static string? Clean(string? text)
    {
        if (text == null || !text.Any(Suspicious)) return text;
        var clean = new StringBuilder(text.Length);
        foreach (var sign in text.EnumerateRunes()) // Half a pair comes out as U+FFFD already.
            clean.Append(sign.Value is '\t' or '\n' or '\r' ? " " : Rune.IsControl(sign) || (sign.Value & 0xfffe) == 0xfffe || sign.Value is >= 0xfdd0 and <= 0xfdef ? "\ufffd" : sign.ToString());
        return clean.ToString();
    }

    private static bool Suspicious(char c) => char.IsControl(c) || char.IsSurrogate(c) || c is >= '\ufdd0' and <= '\ufdef' or >= '\ufffe';
}
