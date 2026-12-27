using System.Globalization;
using System.Text.RegularExpressions;

namespace Sofaro.Core;

/// <summary>What the page with YouTube's player says about itself. Without any browser: the page sends short lines, and this turns
/// them into what the stage needs. What does not fit is ignored.</summary>
public sealed partial class WebTrailer
{
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{11}\z")] private static partial Regex Id();
    public static bool IsId(string? id) => id != null && Id().IsMatch(id);

    public bool Ready { get; private set; }
    public bool Shown { get; private set; }
    public bool Ended { get; private set; }

    // It loads or shows an advertisement. Then it needs more time and is not broken.
    public bool Busy { get; private set; }
    public bool Failed { get; private set; }

    // Paused, by us or by a click with the mouse.
    public bool Stopped { get; private set; }

    // It is gone. That will be the same tomorrow.
    public bool Refused { get; private set; }

    // The owner does not want it here, or YouTube takes this PC for a bot. The page says the same number for both (WebRefusals).
    public bool Unsure { get; private set; }

    // YouTube did not allow the sound without a click. It plays silently.
    public bool Blocked { get; private set; }
    public double At { get; private set; }
    public double Length { get; private set; } // 0 when it is not known yet.

    // Where the last jump leads, until the page says a place near it. It reports only four times a second.
    private const double Near = 3;
    private const int Patience = 8;
    private double? aim;
    private int reports;

    public void Hear(string line)
    {
        var words = line.Split(' ');
        switch (words[0])
        {
            case "ready": Ready = true; break;
            case "blocked": Blocked = true; break;
            case "gone": Failed = true; break;
            case "state" when words.Length == 2:
                Busy = words[1] == "3";
                Shown |= words[1] == "1";
                if (words[1] is "1" or "2") Stopped = words[1] == "2";
                Ended = words[1] == "0" && Shown;
                break;
            case "error" when words.Length == 2:
                Failed = true;
                (Refused, Unsure) = (words[1] == "100", words[1] is "101" or "150");
                break;
            case "place" when words.Length == 3 && Number(words[1]) is { } at && Number(words[2]) is { } length:
                (At, Length) = (at, length);
                if (aim is { } to && (Math.Abs(at - to) < Near || ++reports > Patience)) aim = null;
                break;
        }
    }

    // Null: nobody knows yet how long it is. It never leads to the end, or the trailer would close.
    public double? Jump(double seconds)
    {
        if (!Shown || Length <= 1) return null;
        reports = 0;
        return aim = Math.Clamp((aim ?? At) + seconds, 0, Length - 1);
    }

    private static double? Number(string text) =>
        double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value) && value < 1e6 ? value : null;
}

/// <summary>Which videos YouTube really refuses. When it takes the PC for a bot, it refuses every video with the number that also
/// means "the owner does not want it here". So that number counts only for a single video between two that played shortly before and
/// after it: several of them are YouTube, not their owners. All of it is forgotten when Sofaro ends. Times are in milliseconds.</summary>
public sealed class WebRefusals
{
    private const long Forgotten = 60 * 60_000, Near = 30 * 60_000;
    private readonly Dictionary<string, (long At, bool Sure)> refused = [];
    private readonly List<(string Game, string Video, long? After)> waiting = []; // After: when another one played last before it.
    private string? playing;
    private long? played;

    // Not tried again for now, or every look at the game would begin with a video that does not come. What is not sure is
    // forgotten after an hour: a PC that only sleeps would keep it for days.
    public bool Has(string? video, long now) => video != null && refused.TryGetValue(video, out var one) && (one.Sure || now - one.At < Forgotten);

    // True: it is sure now and can be remembered for longer.
    public bool Add(string game, string video, bool sure, long now)
    {
        refused[video] = (now, sure || refused.GetValueOrDefault(video).Sure);
        if (!sure) waiting.Add((game, video, played));
        playing = null; // The same video as before proves it too, when it plays again.
        return sure;
    }

    // Every frame while a video plays, so YouTube does not mind this PC. Gives the refused one that is sure now, once.
    // All others may be tried again.
    public (string Game, string Video)[] Played(string video, long now)
    {
        played = now;
        if (playing == video) return [];
        playing = video;
        (string Game, string Video)[] since = [.. waiting.Where(one => now - one.After <= Near).Select(one => (one.Game, one.Video))];
        var sure = since.Select(one => one.Video).Distinct().Count() == 1 ? since : [];
        foreach (var one in waiting)
            if (sure.Any(s => s.Video == one.Video)) refused[one.Video] = (now, true);
            else if (!refused.GetValueOrDefault(one.Video).Sure) refused.Remove(one.Video);
        waiting.Clear();
        return sure;
    }
}
