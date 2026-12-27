using System.Globalization;

namespace Sofaro.Core;

// The line under the title: "Arcade · 1988 · Sport". What is not known is left out.
public static class AboutTexts
{
    private static readonly string[] Months = [.. CultureInfo.InvariantCulture.DateTimeFormat.MonthNames.Take(12)];

    // "1988-03-12" is "1988", or exactly "12 March 1988". "1988-03" is "March 1988".
    public static string? Date(string? released, bool exact)
    {
        if (released is not { Length: >= 4 }) return null;
        var parts = released.Split('-');
        if (!exact || parts.Length < 2 || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out int month) || month is < 1 or > 12) return parts[0];
        return (parts.Length > 2 && int.TryParse(parts[2], CultureInfo.InvariantCulture, out int day) ? $"{day} " : "") + $"{Months[month - 1]} {parts[0]}";
    }

    // Without room the genres go from the last to the first, then the date. Null when nothing is known.
    public static string? Line(string? console, string? released, string? genre, bool exact, float available, Func<string, float> measure)
    {
        List<string> genres = [.. (genre ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        var date = Date(released, exact);
        console = console == null ? null : Consoles.Shown(console);
        while (true)
        {
            var line = string.Join(" · ", new[] { console, date, genres.Count == 0 ? null : string.Join(", ", genres) }.Where(part => !string.IsNullOrWhiteSpace(part)));
            if (line.Length == 0) return null;
            if (measure(line) <= available || genres.Count == 0 && date == null) return line;
            if (genres.Count > 0) genres.RemoveAt(genres.Count - 1);
            else if (string.IsNullOrWhiteSpace(console)) return line;
            else date = null;
        }
    }
}

// What the directions, A and B do on the details screen. Exactly one thing is selected: a button, the text or the achievements.
public sealed class AboutReader
{
    private const int Step = 3;

    // Chosen: the text and not the button. Reading: it is open, and Top is its first line.
    public bool Chosen { get; private set; }
    private bool second;

    // The button beside "Play". Up from the text leads back to the button that was selected.
    public bool Trailer => second && !Chosen && !Row;
    public bool Reading { get; private set; }
    public int Top { get; private set; }

    // The row "Achievements" below the text.
    public bool Row { get; private set; }

    // More: something of the text is hidden. Last is the largest Top. List: there is a list behind the row.
    public void Move(int direction, bool more, int last, bool list = false)
    {
        if (Reading) Top = Math.Clamp(Top + direction * Step, 0, Math.Max(0, last));
        else if (direction > 0) (Chosen, Row) = (more && !Row && !(Chosen && list), list && (Chosen || Row || !more));
        else (Chosen, Row) = (Row && more, false);
    }

    // Down leads nowhere any more on the first view, so what comes below it is next.
    public bool AtEnd(bool more, bool list) => !Reading && (Row || !list && (Chosen || !more));

    // The list is gone. The selection goes back to the button.
    public void NoList() => Row = false;

    // There: the button exists now. It can come while the player looks, and then the selection does not move.
    public void Side(int change, bool there)
    {
        if (!Chosen && !Reading && !Row) second = change > 0 ? there : change == 0 && second;
    }

    // No trailer any more, for example because the setting was changed.
    public void NoTrailer() => second = false;

    // True when the press belonged to the text.
    public bool Accept()
    {
        if (!Chosen) return false;
        if (!Reading) (Reading, Top) = (true, 0);
        return true;
    }

    // True when it was open. The text stays selected.
    public bool Back()
    {
        bool open = Reading;
        Reading = false;
        return open;
    }

    public void Reset() => (Chosen, Reading, Top, second, Row) = (false, false, 0, false, false);
}
