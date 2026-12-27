namespace Sofaro.Core;

/// <summary>When the screensaver begins and ends. It gets the time since the last press of any kind and never looks at a clock. Only time in
/// which it might have come counts: nobody presses anything in Sofaro during a game with the mouse, or behind another window.</summary>
public sealed class IdleWatch
{
    public const int Ahead = 3_000; // So long before it begins the first picture is loaded.
    private const int Grace = 1_200; // What was still on its way when it began does not end it at once.
    private const int Gap = 5_000; // No picture for so long: the PC has slept.
    private long begun;
    private long? from, last; // Since when nothing stands in its way. Null at the start: then only the presses count.
    private bool blocked;

    public bool Open { get; private set; }

    // Free: nothing else needs the screen, and Sofaro is in front. After: so many milliseconds without a press, 0 is never.
    public bool Prepares(bool free, long idle, int after, long now) => !Open && free && after > 0 && Rest(idle, now) >= after - Ahead;

    private long Rest(long idle, long now) => blocked || now - last > Gap ? 0 : Math.Min(idle, now - from ?? idle);

    // True when it has just begun or ended.
    public bool Tick(bool free, long idle, int after, long now)
    {
        if (free && (blocked || now - last > Gap)) from = now;
        (blocked, last) = (!free, now);
        if (Open)
        {
            // Something else came up, or a press since it began.
            if (free && after > 0 && (idle >= now - begun || now - begun < Grace)) return false;
            Open = false;
            return true;
        }
        if (!free || after <= 0 || Rest(idle, now) < after) return false;
        (Open, begun) = (true, now);
        return true;
    }
}

/// <summary>Which game comes next. Games played last and games never played take turns, and none comes again before all were there.</summary>
public sealed class IdleBag(IReadOnlyList<string> recent, IReadOnlyList<string> never, Random random)
{
    private readonly List<string> all = [.. recent.Concat(never).Distinct(StringComparer.Ordinal)];
    private readonly HashSet<string> played = [.. recent];
    private readonly List<string> first = [], second = [];
    private string? last;
    private bool turn;

    public int Count => all.Count;

    // Null when there is nothing left to show.
    public string? Next()
    {
        if (all.Count == 0) return null;
        if (first.Count + second.Count == 0)
        {
            Fill(first, all.Where(played.Contains));
            Fill(second, all.Where(id => !played.Contains(id)));
            // The last one of the round before is not the first of this one.
            if (all.Count > 1) foreach (var bag in new[] { first, second }) if (bag.Count > 1 && bag[^1] == last) (bag[0], bag[^1]) = (bag[^1], bag[0]);
        }
        turn = !turn;
        var from = turn && first.Count > 0 || second.Count == 0 ? first : second;
        // The only one of its kind, and it was just there.
        if (from.Count == 1 && from[^1] == last && (from == first ? second : first) is { Count: > 0 } other) from = other;
        last = from[^1];
        from.RemoveAt(from.Count - 1);
        return last;
    }

    /// <summary>The next game with a picture, at most so many looks. Null and not over: call again, there are more. Over: no game has one.
    /// A game without a picture is not asked again.</summary>
    public T? Find<T>(Func<string, T?> picture, int tries, out bool over) where T : class
    {
        for (int i = 0; i < tries && Next() is { } id; i++)
        {
            if (picture(id) is { } found)
            {
                over = false;
                return found;
            }
            Drop(id);
        }
        over = all.Count == 0;
        return null;
    }

    // It has no picture, or its file is gone.
    public void Drop(string id)
    {
        all.Remove(id);
        first.Remove(id);
        second.Remove(id);
    }

    private void Fill(List<string> bag, IEnumerable<string> games)
    {
        bag.AddRange(games);
        for (int i = bag.Count - 1; i > 0; i--)
        {
            int other = random.Next(i + 1);
            (bag[i], bag[other]) = (bag[other], bag[i]);
        }
    }
}

// Blend: how much of the next picture is there. Place moves a little with every picture and slowly while it is seen, so nothing burns in.
public readonly record struct IdleFrame(int Picture, float Blend, float X, float Y, float Size, float NextX, float NextY, float NextSize);

/// <summary>The times and places of the pictures. Numbered from 0, as many as the player lets come.</summary>
public static class IdleShow
{
    public const double Each = 12, Fade = 1.2; // Seconds.
    private const float Way = .05f, Small = .95f;

    public static IdleFrame At(double seconds, bool still)
    {
        int picture = (int)Math.Max(0, Math.Floor(seconds / Each));
        double inside = Math.Max(0, seconds) - picture * Each;
        float blend = inside < Each - Fade ? 0 : still ? inside > Each - Fade / 2 ? 1 : 0 : (float)((inside - (Each - Fade)) / Fade);
        var (x, y, size) = Place(picture, inside + (picture > 0 ? Fade : 0), still);
        var (nextX, nextY, nextSize) = Place(picture + 1, inside - (Each - Fade), still);
        return new(picture, blend, x, y, size, nextX, nextY, nextSize);
    }

    // As parts of the width and height, from the middle.
    private static (float X, float Y, float Size) Place(int picture, double seen, bool still)
    {
        // The golden angle: neighbours lie far apart, and over time every direction comes as often as the others.
        double angle = picture * 2.399963, part = still ? 0 : Math.Clamp(seen / (Each + Fade), 0, 1);
        float x = Way * (float)Math.Cos(angle), y = Way * (float)Math.Sin(angle);
        return (x, y, still ? 1 : Small + (1 - Small) * (float)part);
    }
}
