using System.Globalization;

namespace Sofaro.Core;

public sealed record NewsPart(int Number, DateOnly Day, string Title, (string Name, string Text)[] Lines);

/// <summary>What is new, from one text file in the program. It is shown once after an update and can be read again under About.</summary>
public static class WhatsNew
{
    public static readonly Lazy<NewsPart[]> All = new(() =>
    {
        using var file = typeof(WhatsNew).Assembly.GetManifestResourceStream("whats-new.txt")!;
        using var reader = new StreamReader(file);
        return Read(reader.ReadToEnd());
    });

    // Lines that do not fit are left out: a mistake in this text never stops Sofaro. The test finds it.
    public static NewsPart[] Read(string text)
    {
        List<(int Number, DateOnly Day, string Title, List<(string, string)> Lines)> parts = [];
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#'))
        {
            var fields = line.TrimStart('=').Split('|', 3, StringSplitOptions.TrimEntries);
            if (line.StartsWith("==", StringComparison.Ordinal))
            {
                if (fields.Length == 3 && int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out int number) && DateOnly.TryParseExact(fields[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                    parts.Add((number, day, fields[2], []));
            }
            else if (fields.Length == 2 && parts.Count > 0) parts[^1].Lines.Add((fields[0], fields[1]));
        }
        return [.. parts.Select(part => new NewsPart(part.Number, part.Day, part.Title, [.. part.Lines])).OrderByDescending(part => part.Number)];
    }

    public static int Newest => All.Value.Length == 0 ? 0 : All.Value[0].Number;

    // What this player has not seen. Somebody new has nothing old to compare it with.
    public static NewsPart[] For(int seen) => [.. All.Value.Where(part => part.Number > seen)];
}

/// <summary>The page. Each part is a group. Painted like the settings.</summary>
public sealed class NewsMenu
{
    private readonly Settings settings;
    private readonly NewsPart[] parts;
    private readonly string back;
    private int part, row;

    public SettingsView View { get; private set; }

    public NewsMenu(Settings settings, NewsPart[] parts, string back)
    {
        (this.settings, this.parts, this.back) = (settings, parts, back);
        View = Build();
    }

    public void Move(int step) => Select(part, Math.Clamp(row + step, 0, View.Lines.Length - 1));
    public void Section(int step) => Select(Math.Clamp(part + step, 0, Math.Max(0, parts.Length - 1)), 0);

    private void Select(int inside, int at)
    {
        if ((inside, at) == (part, row)) return;
        (part, row) = (inside, inside == part ? at : 0);
        View = Build();
    }

    private SettingsView Build() => new(part, parts.Length == 0 ? [new(Say.It("Nothing yet"), "", "")] : [.. parts[part].Lines.Select(line => new SettingsLine(line.Name, "", line.Text))], row, settings, false,
        [(HintKey.Back, Say.It("Close")), .. parts.Length > 1 ? [(HintKey.Section, Say.It("Older"))] : Array.Empty<(HintKey, string)>()])
    { Heading = parts.Length == 0 ? Say.It("What is new") : parts[part].Title, Back = back, Groups = parts.Length == 0 ? [""] : [.. parts.Select(one => one.Day.ToString("d MMM yyyy", CultureInfo.InvariantCulture))] };
}
