using Sofaro.Core;

namespace Sofaro.Integrations.Achievements;

/// <summary>Notices while a game runs that something was earned. Only for games that write it into files on this PC: Steam and RetroArch show their own
/// message. After Lumen 1.5 (Achievements.cs). No service is asked, and the folder of the game is searched only once: after that a look costs the
/// time of some files.</summary>
public sealed class ProgressWatch(Func<string[]> files, Func<GameAchievements?> read, TimeProvider time)
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(3), Settles = TimeSpan.FromMilliseconds(500);

    // Until it is stopped. News gets what was earned since the last time, the oldest first, with the whole list. Called on a worker.
    public async Task Run(Action<Achievement[], GameAchievements> news, CancellationToken stop)
    {
        var watched = files();
        if (watched.Length == 0) return;
        // The times first: what is written while the list is read counts as a change.
        var before = Stamp(watched);
        var known = read();
        while (true)
        {
            await Task.Delay(Every, time, stop).ConfigureAwait(false);
            var now = Stamp(watched);
            if (now == before) continue;
            // Games write more than one file, and some write one in pieces.
            await Task.Delay(Settles, time, stop).ConfigureAwait(false);
            before = Stamp(watched);
            var after = read();
            var earned = AchievementNews.Unlocked(known, after);
            known = AchievementNews.Baseline(known, after);
            if (earned.Length > 0) news(earned, after!);
        }
    }

    private static string Stamp(string[] files) => string.Join('|', files.Select(file =>
    {
        try { return new FileInfo(file) is { Exists: true } one ? $"{one.Length} {one.LastWriteTimeUtc.Ticks}" : ""; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return "?"; }
    }));
}
