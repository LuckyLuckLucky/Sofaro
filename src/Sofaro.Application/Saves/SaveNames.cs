using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Sofaro.Application.Saves;

public static class SaveNames
{
    // Work folder of a restore, inside the save folder. Never part of a save.
    public const string Work = ".sofaro-restore-";

    private static readonly HashSet<string> Devices = new(
        [.. new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" }, .. "0123456789¹²³".SelectMany(n => new[] { "COM" + n, "LPT" + n })],
        StringComparer.OrdinalIgnoreCase);

    // A path below a save folder, parts split by "/". Everything Windows would read as something else is refused:
    // a way out, a drive, a second stream, a device, and endings Windows cuts off. Half a letter cannot be stored.
    public static bool Safe(string path) => path.Length is > 0 and < 4000 && path.Split('/').All(SafePart) &&
        !path.StartsWith(Work, StringComparison.OrdinalIgnoreCase);

    private static bool SafePart(string part) => part.Length is > 0 and <= 255 && part[^1] is not ('.' or ' ') &&
        !part.Any(c => c < ' ' || c is '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|') &&
        IsWhole(part) && !Devices.Contains(part.Split('.')[0].TrimEnd(' '));

    // Windows allows one half of a pair of characters in a name. As UTF-8 it would come back as something else.
    private static bool IsWhole(string part)
    {
        for (int i = 0; i < part.Length; i++)
            if (char.IsSurrogate(part[i]) && (i + 1 == part.Length || !char.IsSurrogatePair(part[i], part[++i]))) return false;
        return true;
    }

    private static readonly ConcurrentDictionary<string, Regex> Patterns = new(StringComparer.Ordinal);

    // "*" and "?" stay inside one folder, "**" does not. "#" is a digit.
    public static bool Fits(string pattern, string path) => Patterns.GetOrAdd(pattern, text => new Regex("^" + Regex.Escape(text)
        .Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]").Replace(@"\#", "[0-9]") + "$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)).IsMatch(path);

    public static bool FitsAny(string[]? patterns, string path) => patterns != null && patterns.Any(pattern => Fits(pattern, path));

    // Whether something below this folder can fit. Without it a pattern in a large folder would mean reading all of it.
    public static bool Leads(string pattern, string folder)
    {
        var (wanted, parts) = (pattern.Split('/'), folder.Split('/'));
        for (int i = 0; i < parts.Length; i++)
        {
            if (i < wanted.Length && wanted[i].Contains("**")) return true;
            if (i >= wanted.Length - 1 || !Fits(wanted[i], parts[i])) return false;
        }
        return true;
    }

    // The first parts of a path that together are the save of one game.
    public static string Unit(string path, int parts)
    {
        if (parts <= 0) return path;
        int at = -1;
        for (int i = 0; i < parts; i++)
            if ((at = path.IndexOf('/', at + 1)) < 0) return path;
        return path[..at];
    }

    public static bool Below(string folder, string path) =>
        path.StartsWith(folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
