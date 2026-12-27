namespace Sofaro.Core;

/// <summary>How near two titles come that are not the same. Only good enough to ask the player, never to decide: "E-Swat" comes near
/// "SWAT", and that is another game. The numbers were found with the 232 games of a real library that had no hit.</summary>
public sealed class NearName
{
    public const double Least = .6;
    private const double Spelling = .95, Inside = .6, More = .3;
    private const int Letters = 2, LongEnough = 8, SomeLetters = 5;

    // Words that say nothing about which game it is. "Disney's" stands before many names on one side only.
    private static readonly HashSet<string> Small = ["the", "and", "a", "an", "of", "no", "in", "on", "to", "for", "disneys", "de", "la", "le", "el"];

    private readonly string whole, numbers;
    private readonly HashSet<string> words;
    private readonly int size;

    public NearName(string title)
    {
        var all = NameKey.Words(title);
        whole = string.Concat(all);
        numbers = string.Join(' ', all.Where(word => word.All(char.IsAsciiDigit)).Order(StringComparer.Ordinal));
        words = [.. all.Where(word => !Small.Contains(word))];
        size = words.Sum(word => word.Length);
    }

    // From 0 to 1. Another number is always another game.
    public double To(NearName other)
    {
        if (whole.Length == 0 || other.whole.Length == 0 || numbers != other.numbers) return 0;
        if (whole.Length >= LongEnough && Differ(whole, other.whole) <= Letters) return Spelling;
        if (size == 0 || other.size == 0) return 0;
        int both = words.Where(other.words.Contains).Sum(word => word.Length);
        double share = both / (double)Math.Max(size, other.size);
        // All words of one name are in the other: "DiRT 2" and "Colin McRae: Dirt 2".
        if (both == Math.Min(size, other.size) && both >= SomeLetters) return Inside + More * share;
        return share >= Least ? share : 0;
    }

    // Letters that have to be changed, added or left out. Stops as soon as there are too many.
    private static int Differ(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > Letters) return Letters + 1;
        Span<int> last = stackalloc int[b.Length <= 200 ? b.Length + 1 : 0], now = stackalloc int[last.Length];
        if (last.Length == 0) return Letters + 1;
        for (int i = 0; i < last.Length; i++) last[i] = i;
        for (int i = 1; i <= a.Length; i++)
        {
            now[0] = i;
            int least = i;
            for (int j = 1; j <= b.Length; j++)
            {
                now[j] = Math.Min(Math.Min(last[j] + 1, now[j - 1] + 1), last[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                least = Math.Min(least, now[j]);
            }
            if (least > Letters) return Letters + 1;
            now.CopyTo(last);
        }
        return last[b.Length];
    }
}
