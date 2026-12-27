using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sofaro.Core;

namespace Sofaro.Integrations.Achievements;

internal sealed record Earned(string Id, bool Unlocked, DateTimeOffset? At, AchievementProgress? Progress);

// What a game wrote about its achievements. Anything unexpected is an error: a count that may be wrong is worse than none.
// The formats, and how sure they are:
// - JSON of Goldberg and gbe_fork (LGPL, looked at): certain, from its source steam_user_stats_achievements.cpp. EMPRESS writes the same
//   according to Achievement Watcher and Achievements (PSerban93), no original description exists.
// - INI of CODEX and RUNE: likely. The readme of Achievement Watcher shows the file, the writers never described it.
// - INI of OnlineFix ("achieved", "timestamp"): likely, from Lumen 1.5 and Achievements (PSerban93) only.
internal static partial class ProgressFile
{
    // Lists and settings of the writer, no achievements.
    private static readonly string[] NoAchievement = ["", "SteamAchievements", "Steam", "Steam64"];

    // {"ACH_ID": {"earned": true, "earned_time": 1700000000, "progress": 1, "max_progress": 5}}
    internal static Earned[] Json(JsonElement root, DateTimeOffset now)
    {
        // The writer saves "null" as long as there is nothing.
        if (root.ValueKind == JsonValueKind.Null) return [];
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("has an unknown format");
        List<Earned> found = [];
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("has an unknown format");
            // The writer itself reads a missing "earned" as no.
            found.Add(One(entry.Name, entry.Value.TryGetProperty("earned", out var earned) ? Text(earned) : "false",
                Value("earned_time"), Value("progress"), Value("max_progress"), now));

            string? Value(string name) => entry.Value.TryGetProperty(name, out var value) ? Text(value) : null;
        }
        return [.. found];

        static string? Text(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null
        };
    }

    // [ACH_ID] with Achieved, CurProgress, MaxProgress and UnlockTime, or achieved and timestamp.
    // [SteamAchievements] can list the names of all sections.
    internal static Earned[] FromIni(string text, DateTimeOffset now)
    {
        var ini = Ini.Parse(text);
        if (ini.HasOddLine || ini.Sections.Count == 1) throw new InvalidDataException("is damaged or has an unknown format");
        var found = ini.Sections.Where(section => !NoAchievement.Contains(section.Name, StringComparer.OrdinalIgnoreCase)).Select(section =>
            One(section.Name, section["Achieved"], section["UnlockTime"] ?? section["timestamp"], section["CurProgress"], section["MaxProgress"], now))
            // Some games fill the bar here and never write that it is done (Achievement Watcher names Gears 5 and Gears Tactics).
            .Select(one => one with { Unlocked = one.Unlocked || one.Progress is { } bar && bar.Value == bar.Goal }).ToArray();
        // A listed name without its section: the rest of the file is missing.
        var names = found.Select(one => one.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listed = ini.Sections.Where(section => section.Name.Equals("SteamAchievements", StringComparison.OrdinalIgnoreCase)).SelectMany(section => section.Values);
        if (listed.Any(entry => entry.Key.All(char.IsAsciiDigit) && !names.Contains(entry.Value))) throw new InvalidDataException("is not complete");
        return found;
    }

    private static Earned One(string id, string? earned, string? time, string? value, string? goal, DateTimeOffset now)
    {
        bool unlocked = earned?.ToLowerInvariant() switch
        {
            "1" or "true" => true,
            "0" or "false" => false,
            _ => throw new InvalidDataException("is damaged or has an unknown format")
        };
        var progress = Progress(Number(value), Number(goal), unlocked);
        return new(id, unlocked, unlocked ? Time(Number(time), now) : null, progress);
    }

    internal static AchievementProgress? Progress(double? value, double? goal, bool unlocked) =>
        // A goal of one is only yes or no.
        value is { } now && goal is > 1 ? new(unlocked ? goal.Value : Math.Clamp(now, 0, goal.Value), goal.Value) : null;

    internal static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? number : null;

    // Seconds or milliseconds since 1970. Zero, a cut number and the largest number all mean that the time is not known.
    internal static DateTimeOffset? Time(double? written, DateTimeOffset now)
    {
        if (written is not { } time) return null;
        // As seconds this is the year 5138, as milliseconds 1973.
        if (time >= 100_000_000_000) time /= 1000;
        // Steam started in September 2003. One day more than now, as the clock can have been wrong.
        return time >= 1_063_000_000 && time <= now.AddDays(1).ToUnixTimeSeconds() ? DateTimeOffset.FromUnixTimeSeconds((long)time) : null;
    }

    // "ACH_BIG_DAY" without a title from a list.
    internal static string Readable(string id)
    {
        var name = Prefix().Replace(id, "").Replace('_', ' ').Trim();
        if (!name.Any(char.IsLetter)) return id;
        return name == name.ToUpperInvariant() || name == name.ToLowerInvariant()
            ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.ToLowerInvariant()) : name;
    }

    [GeneratedRegex("^(NEW_)?(ACH|ACHIEVEMENT)_+", RegexOptions.IgnoreCase)] private static partial Regex Prefix();
}
