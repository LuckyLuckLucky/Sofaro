using Sofaro.Core;

namespace Sofaro.Shell;

// The one line above the row, on a canvas of 1600 x 900: the console and the list of now. Temporary until it was seen (114).
internal static partial class Look
{
    internal const int TabGap = 46, KeySize = 32;
    private const int LeastTab = 110; // Less of a cut name says nothing.

    internal readonly record struct Tab(int Index, string Name, float X);

    // How long the neighbours are seen after the player went to another console or list.
    internal const float TurnSeconds = 1.6f;

    // What lies below the line.
    internal static float TabsEnd(float factor) => ClockY + Math.Max(KeySize / 2f, TextSize(Body, factor) * .6f);
    internal static float OfferY(float factor) => TabsEnd(factor) + TextSize(Hints, factor) + 12;

    // The title of the shelf moves down only when large text needs its place. High contrast puts a ground behind it, and that
    // has to fit between the lists and the cases as well. ToCentre: from the top of the ground to the middle of the line.
    internal const float ShelfCasesTop = 262;
    private const float ShelfTitleGap = 6, ToCentre = .414f;
    internal static float ShelfTitleAt(float height, float factor) => Math.Max(ShelfTitleY, TabsEnd(factor) + ShelfTitleGap + height * ToCentre);
    internal static float ShelfTitleRoom(float factor) => (ShelfCasesTop - TabsEnd(factor) - ShelfTitleGap) / (GroundAbove + GroundBelow) * Leading;

    internal const int HintGapLeast = 14, HintGap = 38;
    private static readonly HintKey[] LeastNeeded = [HintKey.Art, HintKey.Section, HintKey.Letter, HintKey.Shelf];

    // Many hints in large text move closer together instead of running out of their room. The least needed ones go last, one after the other.
    internal static (int[] Shown, float Gap) PlaceHints((HintKey Key, float Width)[] hints, float available)
    {
        int[] shown = [.. Enumerable.Range(0, hints.Length)];
        float Needed() => shown.Sum(i => hints[i].Width);
        foreach (var less in LeastNeeded)
            if (Needed() + (shown.Length - 1) * HintGapLeast > available) shown = [.. shown.Where(i => hints[i].Key != less)];
        return (shown, Math.Clamp((available - Needed()) / Math.Max(1, shown.Length - 1), HintGapLeast, HintGap));
    }

    // Console and list beside each other. When both do not fit, the longer one is cut first and each keeps half of the room.
    internal static (string Console, string List) PlaceNow(string console, string list, float available, Func<string, float> measure)
    {
        float first = measure(console), second = measure(list);
        if (first + second <= available) return (console, list);
        float half = available / 2;
        return (Shorten(console, Math.Max(half, available - second), measure), Shorten(list, Math.Max(half, available - first), measure));
    }

    // The chosen name and as many others around it as there is room for, first the next one, then the one before. So it is
    // always there, however many there are. Number is the room behind the chosen name.
    internal static Tab[] PlaceTabs(string[] names, int chosen, float number, float available, Func<string, float> large, Func<string, float> small)
    {
        string name = Shorten(names[chosen], available - number, large);
        float width = large(name) + number, used = width;
        int first = chosen, last = chosen;
        bool right = true, left = true;
        while (right || left)
        {
            if (right) right = last + 1 < names.Length && Fits(last + 1);
            if (right) last++;
            if (left) left = first > 0 && Fits(first - 1);
            if (left) first--;
        }
        // Beside a very long name in large text the next one is cut, but it is there.
        int cut = first < last || available - used < TabGap + LeastTab ? -1 : last + 1 < names.Length ? ++last : first > 0 ? --first : -1;
        var tabs = new Tab[last - first + 1];
        float x = 0;
        for (int i = first; i <= last; i++)
        {
            var shown = i == chosen ? name : i == cut ? Shorten(names[i], available - used - TabGap, small) : names[i];
            tabs[i - first] = new(i, shown, x);
            x += (i == chosen ? width : small(shown)) + TabGap;
        }
        return tabs;

        bool Fits(int i)
        {
            float more = TabGap + small(names[i]);
            if (used + more > available) return false;
            used += more;
            return true;
        }
    }
}
