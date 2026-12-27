using System.Text;

namespace Sofaro.Core;

// What the player adds to the start of one game, written as in Steam: NAME=value NAME2="a b" %command% -argument "with spaces".
// In front of %command% stand variables, behind it arguments. Without it all of it is arguments. Problem says why a line cannot be used.
public sealed record StartLine(string[] Arguments, (string Name, string Value)[] Variables, string? Problem = null)
{
    public const string Option = "start"; // In the library.
    public const int Longest = 500;
    private const string Command = "%command%";

    // Without these no program starts, or it finds nothing of Windows any more.
    private static readonly HashSet<string> OfWindows = new(StringComparer.OrdinalIgnoreCase) { "PATH", "PATHEXT", "SystemRoot", "SystemDrive", "windir", "ComSpec" };

    public static StartLine Parse(string? text)
    {
        static StartLine No(string problem) => new([], [], problem);
        if (string.IsNullOrWhiteSpace(text)) return new([], []);
        if (text.Length > Longest) return No($"It is longer than {Longest} letters.");
        if (text.Any(char.IsControl)) return No("It has a sign that cannot be typed.");
        if (Words(text) is not { } words) return No("A quote is not closed.");
        int at = Array.FindIndex(words, word => word.Equals(Command, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return new(words, []);
        if (Array.FindIndex(words, at + 1, word => word.Equals(Command, StringComparison.OrdinalIgnoreCase)) >= 0) return No($"{Command} can stand there only once.");
        List<(string, string)> variables = [];
        foreach (var word in words[..at])
        {
            int equals = word.IndexOf('=');
            if (equals <= 0) return No($"In front of {Command} only NAME=value can stand, and \"{word}\" is none.");
            string name = word[..equals];
            if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') || char.IsAsciiDigit(name[0])) return No($"\"{name}\" is no name for a variable.");
            if (OfWindows.Contains(name)) return No($"{name} belongs to Windows.");
            variables.RemoveAll(one => one.Item1.Equals(name, StringComparison.OrdinalIgnoreCase)); // The last one counts.
            variables.Add((name, word[(equals + 1)..]));
        }
        return new(words[(at + 1)..], [.. variables]);
    }

    // At spaces outside of quotes. The quotes are left away, because each argument gets its own again at the start. Null: one is not closed.
    private static string[]? Words(string text)
    {
        List<string> words = [];
        var word = new StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in text)
        {
            if (c == '"') (quoted, any) = (!quoted, true); // Also an empty one is a word.
            else if (c != ' ' || quoted)
            {
                word.Append(c);
                any = true;
            }
            else if (any)
            {
                words.Add(word.ToString());
                word.Clear();
                any = false;
            }
        }
        if (any) words.Add(word.ToString());
        return quoted ? null : [.. words];
    }

    // A line that cannot be used changes nothing.
    public Game On(Game game, bool emulated = false)
    {
        if (Problem != null || Arguments.Length + Variables.Length == 0) return game;
        var own = game.Arguments;
        var changed = game with { Variables = Variables.Length == 0 ? game.Variables : Variables };
        if (Arguments.Length == 0) return changed;
        // They belong to the emulator, and it takes them in front of its game: behind "--" PCSX2 reads all of it as the name of a file.
        if (emulated) return changed with { Arguments = [.. Arguments, .. own] };
        // An address takes no arguments. Steam has a second way for that, and the other launchers have none.
        if (own.Append(game.Executable).FirstOrDefault(LauncherLink.Is) is { } address)
            return uint.TryParse(SteamLink.AppId(address), out uint app) ? changed with { Arguments = ["-applaunch", $"{app}", .. Arguments] } : game;
        return changed with { Arguments = [.. own, .. Arguments] };
    }
}
