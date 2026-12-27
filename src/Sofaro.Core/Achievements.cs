namespace Sofaro.Core;

// Achievements as plain values, whatever wrote them.

// None: nothing was ever written. Unreadable: something is there that could not be read completely.
public enum ProgressState { None, Read, Unreadable }

public sealed record AchievementProgress(double Value, double Goal);

// Description of a hidden one is a spoiler until it is unlocked. Icon is a file on this PC.
// Without UnlockedAt an unlocked one has no known time.
public sealed record Achievement(string Id, string Title, string Description = "", bool Hidden = false, string? Icon = null,
    bool Unlocked = false, DateTimeOffset? UnlockedAt = null, AchievementProgress? Progress = null);

// Key says which list this is, so results of different lists are never compared.
// Problem says in plain words what could not be read.
public sealed record GameAchievements(string Key, Achievement[] List, bool WholeList, ProgressState Progress, string? Problem = null)
{
    // Null when unknown. A guess would look like lost progress.
    public int? Total => WholeList ? List.Length : null;
    public int? UnlockedCount => Progress == ProgressState.Unreadable ? null : List.Count(one => one.Unlocked);
}

public static class AchievementTexts
{
    // The row in the details. Null: this game has none, as far as anybody can see.
    public static string? Row(GameAchievements? all) => all switch
    {
        null => null,
        { UnlockedCount: null } => all.List.Length == 0 && all.Total == null ? null : "Cannot be read right now",
        { Total: 0 } => null,
        { Total: { } total, Progress: ProgressState.None } => $"{total}, none found yet",
        { Total: { } total } => $"{all.UnlockedCount} of {total}",
        { UnlockedCount: 0 } => null,
        _ => $"{all.UnlockedCount} unlocked"
    };
}

public static class AchievementNews
{
    // What was unlocked between two results, oldest first. Keep the earlier one with Baseline.
    public static Achievement[] Unlocked(GameAchievements? before, GameAchievements? after)
    {
        // The first look at a game finds everything ever earned. That is no news.
        if (before == null || before.Progress == ProgressState.Unreadable || after is not { Progress: ProgressState.Read } || before.Key != after.Key) return [];
        // Some games change capital letters between their files.
        var known = before.List.Where(one => one.Unlocked).Select(one => one.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. after.List.Where(one => one.Unlocked && !known.Contains(one.Id)).OrderBy(one => one.UnlockedAt ?? DateTimeOffset.MaxValue)];
    }

    // The result to compare the next one with. A file that is gone or half written for a moment must not make everything new again.
    public static GameAchievements? Baseline(GameAchievements? before, GameAchievements? after) =>
        after != null && (before == null || before.Key != after.Key || after.Progress == ProgressState.Read) ? after : before;

    // The clocks of a service, of a game and of this PC do not agree completely.
    private static readonly TimeSpan Slack = TimeSpan.FromMinutes(5);

    // What was earned in a session that has just ended, oldest first. Here and online are what lies on this PC and what a service says, each
    // before and after it. A time decides by itself, also at the first look at a game: what was earned earlier or on another PC is no news.
    // Without a time only what was not there before counts.
    public static Achievement[] AfterGame(DateTimeOffset started, (GameAchievements? Before, GameAchievements? After) here, (GameAchievements? Before, GameAchievements? After) online)
    {
        // Two different lists are never counted together, see AchievementLists.
        if (AchievementLists.One(here.After, online.After)?.Key is not { } key) return [];
        Dictionary<string, Achievement> found = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> known = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (before, after) in new[] { here, online })
        {
            if (before?.Key == key) known.UnionWith(before!.List.Where(one => one.Unlocked).Select(one => one.Id));
            if (after is not { Progress: ProgressState.Read } || after.Key != key) continue;
            var compared = Unlocked(before, after).Select(one => one.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var one in after.List)
                if (one.Unlocked && (one.UnlockedAt is { } at ? at >= started - Slack : compared.Contains(one.Id))) found.TryAdd(one.Id, one);
        }
        return [.. found.Values.Where(one => !known.Contains(one.Id)).OrderBy(one => one.UnlockedAt ?? DateTimeOffset.MaxValue)];
    }

    // The line after a game. Null without any.
    public static string? Line(int count) => count switch { <= 0 => null, 1 => "1 new achievement", _ => $"{count} new achievements" };
}
