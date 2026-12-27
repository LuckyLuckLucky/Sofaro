using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sofaro.Core;

// Everything by which a game can be named in a log: its ids, its titles, its folders and files.
public sealed record ReportName(string Title, string[] Ids, string[] Names);

// Takes out of a line of the report what belongs to the player and helps nobody: the name of the user and of the PC, addresses, numbers
// of accounts and everything that looks like a key. With hide also the names of the games, and then no path keeps its middle, because a
// folder can have the name of a game that nobody told Sofaro.
public sealed partial class ReportCleaner
{
    private const int LongestLine = 2000, Prefix = 4, Many = 5;

    // By their first letters. Short ones count only as a whole word in their own capitals: "Ico" is a game and "ico" an ending.
    private readonly Dictionary<string, (string Plain, string By)[]> names;
    private readonly Dictionary<string, string> shorts = new(StringComparer.Ordinal);
    private readonly (string Word, string By)[] own;
    private readonly bool hide;

    // Users: the name of the user and that of the folder, which can be another one.
    public ReportCleaner(string[] users, string pc, IEnumerable<ReportName> games, bool hide)
    {
        this.hide = hide;
        own = [.. users.Select(user => (user, "<user>")).Append((pc, "<pc>")).Where(one => one.Item1.Trim().Length > 0).DistinctBy(one => one.Item1).OrderByDescending(one => one.Item1.Length)];
        Dictionary<string, string> all = new(StringComparer.Ordinal);
        int number = 0;
        // A folder with many games in it is called like its console, and that says nothing about one of them.
        var list = games.ToArray();
        var shared = list.SelectMany(game => game.Names.Append(game.Title).Select(Plain).Distinct()).CountBy(name => name).Where(one => one.Value >= Many).Select(one => one.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var game in list)
        {
            string by = hide ? $"<game {++number}>" : game.Title;
            foreach (var id in game.Ids) all.TryAdd(Plain(id), by);
            if (!hide) continue;
            foreach (var name in game.Names.Append(game.Title))
                if (Plain(name) is { Length: >= Prefix } plain)
                {
                    if (!shared.Contains(plain) || name == game.Title) all.TryAdd(plain, by);
                }
                else if (name.Trim().Length > 1) shorts.TryAdd(name.Trim(), by);
        }
        // The longest first, or "Portal" would leave the 2 of "Portal 2".
        names = all.Where(one => one.Key.Length >= Prefix).GroupBy(one => one.Key[..Prefix], StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(one => (one.Key, one.Value)).OrderByDescending(one => one.Key.Length).ToArray(), StringComparer.Ordinal);
    }

    private static string Plain(string text) => string.Concat(text.Where(char.IsLetterOrDigit).Select(Base));

    // Without its mark: a title says "Pokémon" and a folder "Pokemon".
    private static char Base(char letter) => char.ToLowerInvariant(char.IsAscii(letter) || char.IsSurrogate(letter) ? letter : letter.ToString().Normalize(NormalizationForm.FormD)[0]);

    public string Clean(string line)
    {
        // At a space, or half a name could stay in front of the cut.
        if (line.Length > LongestLine) line = line[..(line.LastIndexOf(' ', LongestLine) is > 0 and var cut ? cut : LongestLine)] + "…";
        // As JSON writes it, no name would be found.
        line = Escaped().Replace(line, found => ((char)int.Parse(found.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());
        line = Doubled().Replace(line, @"\");
        // The names of games that never came into the library stand in front of these words.
        if (hide && line.IndexOf(" could not be ", StringComparison.Ordinal) is > 0 and var at) line = "<something>" + line[at..];
        line = Games(line);
        line = SignedIn().Replace(line, "//<hidden>@");
        line = Mail().Replace(line, "<mail>");
        line = Share().Replace(line, @"\\<server>");
        line = Home().Replace(line, "$1<user>");
        foreach (var (word, by) in own) line = Words(line, word, by);
        line = Query().Replace(line, "$1?<hidden>");
        line = Named().Replace(line, "$1<hidden>");
        line = Steam().Replace(line, "$1<number>");
        line = Address().Replace(line, "<address>");
        line = Address6().Replace(line, found => found.Value.Contains(':') && System.Net.IPAddress.TryParse(found.Value, out var six) && six.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "<address>" : found.Value);
        line = Key().Replace(line, "<key>");
        line = Account().Replace(line, "<number>");
        line = Company().Replace(line, "$1<hidden>");
        if (!hide) return line;
        line = Path().Replace(line, found => found.Groups[1].Value + @"\…" + (found.Groups[2].Value.LastIndexOf('.') is > 0 and var end && found.Groups[2].Length - end <= 6 ? @"\*" + found.Groups[2].Value[end..] : ""));
        // What stands without a path. The end of a shortened one is "*.exe" already.
        return Program().Replace(line, found => Usual.Contains(found.Value) ? found.Value : "*." + found.Groups[1].Value);
    }

    // Letters and digits only, so that "The Witcher 3: Wild Hunt" is found in "The Witcher 3 Wild Hunt" and "ClimbTheTower" in "Climb the Tower".
    private string Games(string line)
    {
        if (names.Count + shorts.Count == 0) return line;
        var (plain, from) = (new StringBuilder(line.Length), new List<int>(line.Length));
        for (int i = 0; i < line.Length; i++)
            if (char.IsLetterOrDigit(line[i]))
            {
                plain.Append(Base(line[i]));
                from.Add(i);
            }
        var text = plain.ToString();
        var result = new StringBuilder(line.Length);
        int done = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (i > 0 && from[i] == from[i - 1] + 1) continue; // In the middle of a word.
            var (length, by) = At(i);
            if (length == 0) continue;
            result.Append(line, done, from[i] - done).Append(by);
            i += length - 1;
            done = from[i] + 1;
        }
        return result.Append(line, done, line.Length - done).ToString();

        (int, string) At(int i)
        {
            if (i + Prefix <= text.Length && names.TryGetValue(text.Substring(i, Prefix), out var some))
                foreach (var (name, by) in some)
                    if (string.CompareOrdinal(text, i, name, 0, name.Length) == 0 && Ends(i + name.Length)) return (name.Length, by);
            int end = i;
            while (!Ends(end + 1)) end++;
            return shorts.TryGetValue(line[from[i]..(from[end] + 1)], out var whole) ? (end - i + 1, whole) : default;
        }

        bool Ends(int i) => i >= text.Length || from[i] > from[i - 1] + 1;
    }

    // One or two letters stand in half of all words. They count only between slashes.
    private static string Words(string line, string word, string by)
    {
        for (int at = 0; (at = line.IndexOf(word, at, StringComparison.OrdinalIgnoreCase)) >= 0;)
        {
            char before = at == 0 ? ' ' : line[at - 1], after = at + word.Length == line.Length ? ' ' : line[at + word.Length];
            bool whole = word.Length > 2 ? !char.IsLetterOrDigit(before) && !char.IsLetterOrDigit(after) : before is '\\' or '/' && after is '\\' or '/';
            if (whole) line = line[..at] + by + line[(at + word.Length)..];
            at += whole ? by.Length : word.Length;
        }
        return line;
    }

    [GeneratedRegex(@"\\u([0-9A-Fa-f]{4})")] private static partial Regex Escaped();
    // Not the two in front of a share.
    [GeneratedRegex(@"(?<=[^\\\s""])\\\\")] private static partial Regex Doubled();
    [GeneratedRegex(@"([\\/]Users[\\/]+)[^\\/""<>|:*?]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Home();
    [GeneratedRegex(@"//[^/\s@]+@")] private static partial Regex SignedIn();
    [GeneratedRegex(@"[\w.+-]{1,64}@[\w-]{1,64}(?:\.[\w-]{1,64})+")] private static partial Regex Mail();
    [GeneratedRegex(@"(https?://[^\s?]+)\?\S+")] private static partial Regex Query();
    [GeneratedRegex(@"\b((?:api[_ -]?)?(?:key|token|secret|password|passwort|signature)""?\s*[=:]\s*""?)[^\s"",;]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Named();
    [GeneratedRegex(@"(?<![\\\w:])\\\\[\w.-]+(?=\\)")] private static partial Regex Share();
    [GeneratedRegex(@"(OneDrive - )[^\\/""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Company();
    // A program alone names its game as well. These name none.
    [GeneratedRegex(@"[^\s\\/""'(<>*]+\.(exe|lnk|bat|cmd|url)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Program();
    private static readonly HashSet<string> Usual = new(StringComparer.OrdinalIgnoreCase) { "Sofaro.exe", "steam.exe", "explorer.exe", "EpicGamesLauncher.exe", "GalaxyClient.exe", "retroarch.exe", "Playnite.DesktopApp.exe" };
    // Numbers of accounts and of games: "userdata\123", "[U:1:123]", "appmanifest_620", "rungameid/620", "/app/620".
    [GeneratedRegex(@"(userdata[\\/]+|U:1:|appmanifest_|rungameid/|/apps?/|appid\W{1,3})\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Steam();
    // Four numbers are also the version of a driver, so each must fit into an address.
    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?!\.?\d)")] private static partial Regex Address();
    // The new kind. A time of day is none, that says Windows.
    [GeneratedRegex(@"(?<![\w:])[0-9A-Fa-f:]{3,45}(?![\w:])")] private static partial Regex Address6();
    // Long runs of letters and digits with both in them. A word has no digits, and a number no letters.
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?=[A-Za-z_-]{0,200}\d)(?=[\d_-]{0,200}[A-Za-z])[A-Za-z0-9_-]{24,}(?![\p{L}\p{N}])")] private static partial Regex Key();
    [GeneratedRegex(@"(?<![\d.])\d{8,}(?![\d.])")] private static partial Regex Account();
    // A drive or a share, all folders up to the last slash, and the last name up to a space.
    // What was already taken out stands between < and >.
    [GeneratedRegex(@"((?<![A-Za-z])[A-Za-z]:|(?<![\\\w:])\\(?=\\[\w<]))[\\/]+(?:(?:<[a-z]+[ \d]*>|[^\\/""<>|:*?])+[\\/]+)*((?:<[a-z]+[ \d]*>|[^\\/""<>|:*?\s])*)")] private static partial Regex Path();
}

public sealed record ReportPart(string Name, string[] Lines);

public static class ReportFile
{
    public const int LastLines = 300;

    // The path of the new file. An older one of the same day stays, and one that could not be written whole leaves nothing behind.
    public static string Write(string folder, IEnumerable<ReportPart> parts, DateTime now)
    {
        var text = string.Join("\r\n\r\n", parts.Select(part => $"== {part.Name}\r\n{string.Join("\r\n", part.Lines)}"));
        for (int i = 1; ; i++)
        {
            var path = System.IO.Path.Combine(folder, $"Sofaro-report-{now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}{(i == 1 ? "" : $"-{i}")}.txt");
            if (File.Exists(path)) continue;
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, text + "\r\n");
                File.Move(temp, path);
            }
            finally { File.Delete(temp); }
            return path;
        }
    }

    // The end of a log, also of one that is being written. Empty when there is none.
    public static string[] End(string path, int most = LastLines)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // A log can be very long. Its end is enough, and the first line of that is cut off somewhere.
            const int room = 256 * 1024;
            bool cut = stream.Length > room;
            if (cut) stream.Position = stream.Length - room;
            using var reader = new StreamReader(stream);
            var lines = reader.ReadToEnd().Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Trim().Length > 0);
            return [.. (cut ? lines.Skip(1) : lines).TakeLast(most)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    // A line of the log of the starts, for a person: "2026-12-24 10:33:50 game seen, <id>, exit code 0. Why".
    public static string Start(string json)
    {
        try
        {
            using var row = JsonDocument.Parse(json);
            string? Text(string name) => row.RootElement.TryGetProperty(name, out var value) && value.ValueKind is not JsonValueKind.Null ? value.ToString() : null;
            if (Text("Event") is not { } what) return json;
            var at = DateTimeOffset.TryParse(Text("At"), CultureInfo.InvariantCulture, out var time) ? time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "";
            // Which service somebody watches helps nobody.
            var id = Text("GameId") is { } name && WebApps.Is(name) ? "a web app" : Text("GameId");
            return $"{at} {what}, {id}{(Text("ExitCode") is { } code ? $", exit code {code}" : "")}{(Text("Cause") is { } why ? $". {why}" : "")}";
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return json; }
    }
}

/// <summary>The page "Report": what stands in it can be read before it is saved. It is a file for the player to pass on, nothing is ever sent.
/// Painted like the settings.</summary>
public sealed class ReportMenu
{
    public const int Width = 38; // So many letters fit into one row beside a model, capitals too, and in very large text. About 49 usual ones do, measured on 2026-12-27.

    private enum Kind { Place, Names, Part }

    private readonly Settings settings; // The screen of the settings paints this too.
    private TransferPlace[] places = [];
    private ReportPart[] parts = [];
    private bool collecting = true, failed;
    private (Kind Kind, string Name) at = (Kind.Names, ""); // The row by what it is. Places and parts can come and go.
    private bool chosen; // By the player. Until then the first row is it.
    private (string Folder, string Value, string Help)? said;
    private (string Name, SettingsLine[] Lines)? open; // The part that is read, already in pieces that fit.
    private int line;

    public bool Names { get; private set; }
    public SettingsView View { get; private set; }
    public ReportPart[] Parts => parts;

    public ReportMenu(Settings settings)
    {
        this.settings = settings;
        View = Build();
    }

    public void Take(TransferPlace[] there, ReportPart[] found)
    {
        (places, parts, collecting, failed) = (there, found, false, false);
        if (!chosen && places.Length > 0) at = (Kind.Place, places[0].Folder);
        View = Build();
    }

    // Collected anew. Until it is done nothing can be read or saved.
    public void Collect()
    {
        (parts, collecting, failed, said, open) = ([], true, false, null, null);
        View = Build();
    }

    public void Fail()
    {
        (parts, collecting, failed) = ([], false, true);
        View = Build();
    }

    private (Kind Kind, string Name)[] Rows => [.. places.Select(place => (Kind.Place, place.Folder)), (Kind.Names, ""), .. parts.Select(part => (Kind.Part, part.Name))];
    private int Row => Math.Max(0, Array.IndexOf(Rows, at) is >= 0 and var row ? row : Array.IndexOf(Rows, (Kind.Names, "")));

    public void Move(int step)
    {
        if (open is { } text) line = Math.Clamp(line + step, 0, text.Lines.Length - 1);
        else
        {
            var rows = Rows;
            var next = rows[Math.Clamp(Row + step, 0, rows.Length - 1)];
            (at, chosen) = (next, true);
        }
        View = Build();
    }

    // The folder to save to. Changed: the names of the games are in it now, or no more, so it has to be collected anew.
    public (string? Save, bool Changed) Accept()
    {
        if (open != null) return default;
        at = Rows[Row];
        chosen = true;
        if (at.Kind == Kind.Place) return (collecting || failed ? null : at.Name, false);
        if (at.Kind == Kind.Names)
        {
            if (!failed) Names = !Names;
            Collect();
            return (null, true);
        }
        open = (at.Name, [.. parts.First(part => part.Name == at.Name).Lines.DefaultIfEmpty("Nothing").SelectMany(Pieces).Select(text => new SettingsLine(text, "", ""))]);
        line = 0;
        View = Build();
        return default;
    }

    // To the place it was saved to, also when the player has gone on.
    public void Say(string folder, string value, string help)
    {
        said = (folder, value, help);
        View = Build();
    }

    // False: the page closes.
    public bool Back()
    {
        if (open == null) return false;
        open = null;
        View = Build();
        return true;
    }

    // At a space when there is one, and what goes on is moved in.
    private static IEnumerable<string> Pieces(string text)
    {
        for (bool first = true; ; first = false)
        {
            int room = first ? Width : Width - 3;
            if (text.Length <= room)
            {
                yield return first ? text : "   " + text;
                yield break;
            }
            int cut = text.LastIndexOf(' ', room);
            if (cut < room / 2) cut = room;
            yield return (first ? "" : "   ") + text[..cut];
            text = text[cut..].TrimStart();
        }
    }

    private SettingsLine[] Lines() => [.. places.Select(place => said is { } last && last.Folder == place.Folder ? new SettingsLine($"Save to {place.Name}", last.Value, last.Help, Opens: true)
            : new SettingsLine($"Save to {place.Name}", "", "One text file for somebody who helps you. Sofaro sends nothing. You can read everything that is in it below.", Opens: true)),
        new("Names of games", collecting ? "Collecting…" : failed ? "Could not be collected" : Names ? "In it" : "Left out",
            "Without them it says \"game 12\" everywhere, and paths lose their middle. Your user name, keys and addresses are always taken out.", Opens: true),
        .. parts.Select(part => new SettingsLine(part.Name, part.Lines.Length == 1 ? "1 line" : $"{part.Lines.Length} lines", "What Sofaro would write into the file.", Opens: true))];

    private SettingsView Build()
    {
        if (open is { } text) return new(0, text.Lines, line, settings, false, [(HintKey.Back, "Back")]) { Heading = text.Name, Back = "Report", Groups = ["For a helper"] };
        var kind = Rows[Row].Kind;
        return new(0, Lines(), Row, settings, false, kind == Kind.Place && (collecting || failed) ? [(HintKey.Back, "Back")]
            : [(HintKey.Accept, kind switch { Kind.Place => "Save", Kind.Names => failed ? "Try again" : "Change", _ => "Read" }), (HintKey.Back, "Back")])
        { Heading = "Report", Back = "Settings", Groups = ["For a helper"] };
    }
}
