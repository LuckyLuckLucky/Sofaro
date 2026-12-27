using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Sofaro.Core;

// What the player reads, in the chosen language. The English text is the key, as in gettext: Say.It("Sleep"), Say.It($"{count} games").
// Only what is shown goes through here. Rules compare values and never these texts, and logs, reports and traces stay English.
public static class Say
{
    private static volatile Language now = Language.English;

    public static Language Now { get => now; set => now = value; }
    public static string It(string english) => now.Of(english);
    // The compiler takes this one for every text with values in it, so the values never become a part of the key.
    public static string It(SaidText text) => now.Of(text);
}

// "{count} games" as the pattern "{0} games" and its values.
[InterpolatedStringHandler]
public readonly struct SaidText(int literals, int values)
{
    private readonly StringBuilder pattern = new(literals + 3 * values);
    private readonly List<(object? Value, string? Format)> found = new(values);

    public void AppendLiteral(string text) => pattern.Append(text.Replace("{", "{{").Replace("}", "}}"));
    public void AppendFormatted<T>(T value) => AppendFormatted(value, null);
    public void AppendFormatted<T>(T value, string? format)
    {
        pattern.Append('{').Append(found.Count).Append('}');
        found.Add((value, format));
    }

    internal string Pattern => pattern.ToString();
    internal IReadOnlyList<(object? Value, string? Format)> Values => found;
}

public sealed class Language
{
    // How many forms a language has for "game, games", and which one belongs to a number. From the plural rules of Unicode (CLDR), for whole numbers.
    private static readonly FrozenDictionary<string, (int Forms, Func<long, int> Form)> Rules = new Dictionary<string, (int, Func<long, int>)>
    {
        ["en"] = (2, n => n == 1 ? 0 : 1), ["de"] = (2, n => n == 1 ? 0 : 1), ["es"] = (2, n => n == 1 ? 0 : 1), ["it"] = (2, n => n == 1 ? 0 : 1), ["tr"] = (2, n => n == 1 ? 0 : 1),
        ["fr"] = (2, n => n is 0 or 1 ? 0 : 1), ["pt"] = (2, n => n is 0 or 1 ? 0 : 1),
        ["pl"] = (3, n => n == 1 ? 0 : n % 10 is >= 2 and <= 4 && n % 100 is not (>= 12 and <= 14) ? 1 : 2),
        ["ru"] = (3, n => n % 10 == 1 && n % 100 != 11 ? 0 : n % 10 is >= 2 and <= 4 && n % 100 is not (>= 12 and <= 14) ? 1 : 2),
        ["ja"] = (1, _ => 0), ["ko"] = (1, _ => 0), ["zh"] = (1, _ => 0)
    }.ToFrozenDictionary();

    public static readonly Language English = new("en", CultureInfo.InvariantCulture, []);
    // Every text between brackets, with accents and a third longer. On the screen it shows what was forgotten and what does not fit.
    public static readonly Language MadeUp = new("made-up", CultureInfo.InvariantCulture, []);

    private readonly CultureInfo culture;
    private readonly FrozenDictionary<string, string[]> texts;
    private readonly Func<long, int> form;

    public string Code { get; }

    private Language(string code, CultureInfo culture, Dictionary<string, string[]> texts)
    {
        (Code, this.culture, this.texts) = (code, culture, texts.ToFrozenDictionary(StringComparer.Ordinal));
        form = Rules.TryGetValue(Main(code), out var rule) ? rule.Form : _ => 0;
    }

    private static string Main(string code) => code.Split('-')[0];

    // One file: the English text and its translation, or a list of forms where a number stands in it. A text that does not fit stays English,
    // and so does everything when the file is damaged. A language never stops Sofaro.
    public static Language Read(string code, ReadOnlySpan<byte> file)
    {
        try
        {
            var texts = Parse(file).Where(one => Wrong(code, one.Key, one.Value) == null).ToDictionary();
            return new(code, CultureInfo.GetCultureInfo(code), texts);
        }
        catch (Exception error) when (error is JsonException or CultureNotFoundException or InvalidOperationException) { return English; }
    }

    // Everything a file lacks or has too much, for the test that compares it with the code.
    public static string[] Problems(string code, ReadOnlySpan<byte> file, IReadOnlyCollection<string> used)
    {
        var texts = Parse(file);
        return [.. used.Except(texts.Keys).Select(key => $"missing: {key}"), .. texts.Keys.Except(used).Select(key => $"not in the code: {key}"),
            .. texts.Select(one => Wrong(code, one.Key, one.Value) is { } wrong ? $"{wrong}: {one.Key}" : null).OfType<string>()];
    }

    private static Dictionary<string, string[]> Parse(ReadOnlySpan<byte> file)
    {
        var reader = new Utf8JsonReader(file);
        using var all = JsonDocument.ParseValue(ref reader);
        Dictionary<string, string[]> texts = new(StringComparer.Ordinal);
        foreach (var one in all.RootElement.EnumerateObject())
            texts[one.Name] = one.Value.ValueKind == JsonValueKind.Array ? [.. one.Value.EnumerateArray().Select(form => form.GetString() ?? "")] : [one.Value.GetString() ?? ""];
        return texts;
    }

    private static string? Wrong(string code, string key, string[] forms)
    {
        if (forms.Length == 0 || forms.Any(string.IsNullOrWhiteSpace)) return "empty";
        var values = Places(key);
        if (values == null) return "no pattern";
        if (forms.Length != 1 && (values.Length == 0 || !Rules.TryGetValue(Main(code), out var rule) || forms.Length != rule.Forms)) return "wrong number of forms";
        // The words can stand in another order, but each value has to be there.
        return forms.All(form => Places(form) is { } there && there.SequenceEqual(values)) ? null : "other values";
    }

    // The numbers of the values, each once and in order. Null when a bracket is not closed or something else stands in it.
    private static int[]? Places(string pattern)
    {
        SortedSet<int> found = [];
        return Fill(pattern, i => { found.Add(i); return ""; }) == null ? null : [.. found];
    }

    private static string? Fill(string pattern, Func<int, string> value)
    {
        StringBuilder text = new(pattern.Length + 16);
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c is not ('{' or '}')) text.Append(c);
            else if (i + 1 < pattern.Length && pattern[i + 1] == c) { text.Append(c); i++; }
            else
            {
                int end = c == '{' ? pattern.IndexOf('}', i) : -1;
                if (end < 0 || !int.TryParse(pattern.AsSpan(i + 1, end - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return null;
                text.Append(value(number));
                i = end;
            }
        }
        return text.ToString();
    }

    public string Of(string english) => this == MadeUp ? Longer(english, braces: false) : texts.TryGetValue(english, out var found) ? Fill(found[0], _ => "") ?? english : english;

    public string Of(SaidText text)
    {
        var pattern = text.Pattern;
        var values = text.Values;
        string Value(int i) => values[i] is { Value: IFormattable number, Format: var format } ? number.ToString(format, culture) : values[i].Value?.ToString() ?? "";
        if (this == MadeUp) pattern = Longer(pattern, braces: true);
        else if (texts.TryGetValue(pattern, out var forms))
            pattern = forms.Length == 1 ? forms[0] : forms[form(values.Select(one => one.Value).Select(Count).FirstOrDefault(count => count != null) ?? 0)];
        return Fill(pattern, Value)!;
    }

    private static long? Count(object? value) => value switch { int n => Math.Abs((long)n), long n => n == long.MinValue ? 0 : Math.Abs(n), uint n => n, _ => null };

    private static string Longer(string text, bool braces)
    {
        const string from = "aeiouyAEIOUYcnszCNSZ", to = "áéíóúýÁÉÍÓÚÝçñšžÇÑŠŽ";
        StringBuilder made = new("[");
        bool value = false;
        for (int at = 0; at < text.Length; at++)
        {
            char c = text[at];
            // A bracket that belongs to the text is written twice.
            if (braces) value = c == '{' && at + 1 < text.Length && char.IsAsciiDigit(text[at + 1]) || value && c != '}';
            made.Append(!value && from.IndexOf(c) is >= 0 and var i ? to[i] : c);
        }
        return made.Append('·', (text.Length + 2) / 3).Append(']').ToString();
    }
}
