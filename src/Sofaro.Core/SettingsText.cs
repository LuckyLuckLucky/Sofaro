using System.Text.RegularExpressions;

namespace Sofaro.Core;

// Ini: "key = value" below "[section]". Toml: the same, with a comment behind the value. Yaml: "key: value", the section is the line above that ends with a
// colon. Xml: one element with this name in the whole file. Json: one member with this name, only changed when it is there.
public enum SettingsKind { Ini, Toml, Yaml, Xml, Json }

/// <summary>Changes one value in the settings file of another program and leaves every other character as it is. Values are the raw text of the file,
/// with its quotes. A file in which the place is not clear is never changed.</summary>
public static class SettingsText
{
    private readonly record struct Place(int Start, int Length); // Of the value.
    // Lines without their ends. RetroArch has no sections, there the name is "".
    private readonly record struct Line(int Start, int End, int Next);

    // Null: it is not there. Clear is false when it is there more than once, then nobody knows which one counts.
    public static string? Read(SettingsKind kind, string text, string section, string name, out bool clear)
    {
        var places = Places(kind, text, section, name);
        clear = places.Count <= 1;
        return places.Count == 0 ? null : text.Substring(places[0].Start, places[0].Length);
    }

    // Null as the value takes the line out again. Returns null when the file cannot be changed there.
    public static string? Write(SettingsKind kind, string text, string section, string name, string? value)
    {
        var places = Places(kind, text, section, name);
        if (places.Count > 1) return null;
        if (places.Count == 1)
        {
            if (value != null) return string.Concat(text.AsSpan(0, places[0].Start), value, text.AsSpan(places[0].Start + places[0].Length));
            if (kind == SettingsKind.Json) return null;
            var line = Lines(text).First(one => places[0].Start >= one.Start && places[0].Start <= one.End);
            var without = text.Remove(line.Start, line.Next - line.Start);
            return kind == SettingsKind.Xml ? without : WithoutEmpty(kind, without, section);
        }
        return value == null ? text : Add(kind, text, section, name, value);
    }

    private static List<Place> Places(SettingsKind kind, string text, string section, string name)
    {
        List<Place> found = [];
        var key = Regex.Escape(name);
        if (kind == SettingsKind.Xml)
        {
            foreach (Match one in Regex.Matches(text, $@"<{key}>([^<]*)</{key}>")) found.Add(Of(one.Groups[1], 0));
            return found;
        }
        if (kind == SettingsKind.Json)
        {
            foreach (Match one in Regex.Matches(text, $@"""{key}""\s*:\s*(""[^""\\]*""|[\w.+-]+)")) found.Add(Of(one.Groups[1], 0));
            return found;
        }
        // Dolphin and PCSX2 read their names without looking at capitals.
        var pattern = new Regex(kind switch
        {
            SettingsKind.Toml => $@"^\s*{key}\s*=\s*(""[^""]*""|'[^']*'|[^#]*?)\s*(#.*)?$",
            SettingsKind.Yaml => $@"^{(section.Length == 0 ? "" : @"\s+")}{key}:(?:\s+(.*?))?\s*$",
            _ => $@"^\s*{key}\s*=\s*(.*?)\s*$"
        }, kind == SettingsKind.Ini ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant : RegexOptions.CultureInvariant);
        var inside = section.Length == 0;
        foreach (var line in Lines(text))
        {
            var content = text[line.Start..line.End];
            if (Head(kind, content) is { } head) inside = section.Length == 0 ? kind == SettingsKind.Yaml : Same(kind, head, section);
            if (!inside || pattern.Match(content) is not { Success: true } match) continue;
            // An empty value has its place behind the sign.
            found.Add(match.Groups[1].Success ? Of(match.Groups[1], line.Start) : new(line.End, 0));
        }
        return found;
        static Place Of(Group group, int from) => new(from + group.Index, group.Length);
    }

    private static string? Add(SettingsKind kind, string text, string section, string name, string value)
    {
        var end = text.Contains("\r\n") || text.Length == 0 && OperatingSystem.IsWindows() ? "\r\n" : "\n";
        if (kind == SettingsKind.Json) return null;
        if (kind == SettingsKind.Xml)
        {
            // Directly below the outermost element.
            var root = Regex.Match(text, @"<[A-Za-z_][\w.-]*(\s[^<>]*)?(?<!/)>[ \t]*(\r?\n)?");
            if (!root.Success) return null;
            var at = root.Index + root.Length;
            return text.Insert(at, (root.Groups[2].Success ? "" : end) + $"    <{name}>{value}</{name}>{end}");
        }
        var lines = Lines(text);
        int head = section.Length == 0 ? -1 : lines.FindIndex(line => Head(kind, text[line.Start..line.End]) is { } one && Same(kind, one, section));
        if (head >= 0 && lines.FindIndex(head + 1, line => Head(kind, text[line.Start..line.End]) is { } one && Same(kind, one, section)) >= 0) return null;
        // The same spelling as the lines around it: "a=b" or "a = b".
        var tight = kind == SettingsKind.Ini && lines.Select(line => text[line.Start..line.End]).FirstOrDefault(line => Regex.IsMatch(line, @"^\s*[^\[;#=]+=")) is { } sample && Regex.IsMatch(sample, @"^[^=]*\S=(\S|$)");
        var made = kind == SettingsKind.Yaml ? $"{(section.Length == 0 ? "" : "  ")}{name}: {value}" : tight ? $"{name}={value}" : $"{name} = {value}";
        if (section.Length > 0 && head < 0)
        {
            var open = text.Length == 0 || text.EndsWith('\n') ? "" : end;
            return text + open + (text.Length == 0 || kind == SettingsKind.Yaml ? "" : end) + (kind == SettingsKind.Yaml ? $"{section}:" : $"[{section}]") + end + made + end;
        }
        if (section.Length == 0 && kind == SettingsKind.Yaml) return text + (text.Length == 0 || text.EndsWith('\n') ? "" : end) + made + end;
        // Behind the last line of the section that says something.
        int last = head;
        for (int i = head + 1; i < lines.Count && Head(kind, text[lines[i].Start..lines[i].End]) == null; i++)
            if (!string.IsNullOrWhiteSpace(text[lines[i].Start..lines[i].End])) last = i;
        if (last < 0) return made + end + text;
        var after = lines[last];
        return after.Next == after.End ? text + end + made : text.Insert(after.Next, made + end);
    }

    // A section in which nothing is left goes too, with the empty line before it.
    private static string WithoutEmpty(SettingsKind kind, string text, string section)
    {
        var lines = Lines(text);
        int head = section.Length == 0 ? -1 : lines.FindIndex(line => Head(kind, text[line.Start..line.End]) is { } one && Same(kind, one, section));
        if (head < 0) return text;
        int next = head + 1;
        while (next < lines.Count && string.IsNullOrWhiteSpace(text[lines[next].Start..lines[next].End])) next++;
        if (next < lines.Count && Head(kind, text[lines[next].Start..lines[next].End]) == null) return text;
        int first = head > 0 && next == lines.Count && string.IsNullOrWhiteSpace(text[lines[head - 1].Start..lines[head - 1].End]) ? head - 1 : head;
        return text.Remove(lines[first].Start, (next < lines.Count ? lines[next].Start : text.Length) - lines[first].Start);
    }

    private static string? Head(SettingsKind kind, string line) => kind == SettingsKind.Yaml
        ? line.Length > 1 && !char.IsWhiteSpace(line[0]) && line[0] is not ('#' or '-') ? line.TrimEnd().TrimEnd(':') : null
        : line.Trim() is ['[', .. var name, ']'] ? name.Trim() : null;

    private static bool Same(SettingsKind kind, string one, string other) => string.Equals(one, other, kind == SettingsKind.Ini ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static List<Line> Lines(string text)
    {
        List<Line> lines = [];
        for (int at = 0; at < text.Length;)
        {
            int end = text.IndexOf('\n', at), next = end < 0 ? text.Length : end + 1;
            if (end < 0) end = text.Length;
            else if (end > at && text[end - 1] == '\r') end--;
            lines.Add(new(at, end, next));
            at = next;
        }
        return lines;
    }
}
