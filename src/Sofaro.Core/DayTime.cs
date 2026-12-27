using System.Globalization;

namespace Sofaro.Core;

// The time of day as the player wants to read it, in one place for every screen.
public static class DayTime
{
    // Set by the screen when the settings change. A bool, so any thread may read it.
    public static bool TwelveHours { get; set; }

    // Every screen keeps so much room for the clock.
    public static string Widest => Text(new(2000, 1, 1, 0, 0, 0));

    public static string Text(DateTime time) => Text(time, TwelveHours);
    public static string Text(DateTime time, bool twelve) => time.ToString(twelve ? "h:mm tt" : "HH:mm", CultureInfo.InvariantCulture);
}
