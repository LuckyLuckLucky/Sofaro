namespace Sofaro.Integrations.Achievements;

// Sections with "key = value". Keys ignore case, names can contain dots.
internal sealed class Ini
{
    internal sealed record Section(string Name, List<(string Key, string Value)> Values)
    {
        internal string? this[string key] => Values.FirstOrDefault(v => v.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
    }

    // Values above the first section are in one without a name.
    internal List<Section> Sections { get; }

    // A line that is none of the known ones. A file that was cut off often ends with one.
    internal bool HasOddLine { get; private init; }

    internal static Ini Parse(string text)
    {
        List<Section> sections = [new("", [])];
        bool odd = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            int equals = line.IndexOf('=');
            if (line[0] == '[' && line[^1] == ']') sections.Add(new(line[1..^1].Trim(), []));
            else if (equals > 0) sections[^1].Values.Add((line[..equals].Trim(), line[(equals + 1)..].Trim()));
            else odd = true;
        }
        return new(sections) { HasOddLine = odd };
    }

    private Ini(List<Section> sections) => Sections = sections;

    internal string? Value(string key) => Sections.Select(section => section[key]).FirstOrDefault(value => value != null);
}
