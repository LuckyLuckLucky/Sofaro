namespace Sofaro.Core;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    internal int Distance(Rgb other) =>
        Math.Abs(R - other.R) + Math.Abs(G - other.G) + Math.Abs(B - other.B);
}

public readonly record struct CoverPalette(Rgb Main, Rgb Far)
{
    private static readonly CoverPalette Neutral = new(new(255, 255, 255), new(65, 103, 158));

    public static CoverPalette FromRgba(ReadOnlySpan<byte> pixels)
    {
        // Normalise brightness before counting, so shadows of one hue stay together.
        var bins = new Dictionary<int, (Rgb Colour, int Count)>();
        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            int r = pixels[i], g = pixels[i + 1], b = pixels[i + 2];
            int peak = Math.Max(r, Math.Max(g, b));
            if (pixels[i + 3] < 128 || peak - Math.Min(r, Math.Min(g, b)) < 32) continue;
            var colour = new Rgb((byte)(255 * r / peak), (byte)(255 * g / peak), (byte)(255 * b / peak));
            int key = (colour.R >> 5) * 64 + (colour.G >> 5) * 8 + (colour.B >> 5);
            bins[key] = (colour, bins.GetValueOrDefault(key).Count + 1);
        }
        if (bins.Count < 2) return Neutral;
        var main = bins.Values.MaxBy(x => x.Count);
        var far = bins.Values.Where(x => x.Count * 50L >= main.Count && x.Colour.Distance(main.Colour) >= 120)
            .DefaultIfEmpty().MaxBy(x => x.Colour.Distance(main.Colour) * Math.Sqrt(x.Count));
        return far.Count == 0 ? Neutral : new(main.Colour, far.Colour);
    }

    public static uint TitleHash(string title)
    {
        uint hash = 2166136261;
        foreach (char c in title) hash = unchecked((hash ^ c) * 16777619);
        return hash;
    }

    public static CoverPalette Placeholder(string title)
    {
        uint hash = TitleHash(title);
        byte Channel(int shift) => (byte)(55 + (hash >> shift) % 191);
        return new(new(255, Channel(0), Channel(8)), new(45, Channel(16), 230));
    }

    public static string FileStem(string id)
    {
        var stem = new string(id.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray());
        var name = stem.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool device = name is "CON" or "PRN" or "AUX" or "NUL" ||
            (name.Length == 4 && name[..3] is "COM" or "LPT" && "123456789¹²³".Contains(name[3]));
        return device ? "_" + stem : stem;
    }
}
