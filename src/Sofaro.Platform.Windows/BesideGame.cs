using Sofaro.Core;

namespace Sofaro.Platform.Windows;

internal enum Role { Game, Launcher, Other }
internal enum RunState { Runs, Waits, Ended }

// Programs a game can open or be started by. They take over its job, live on after it, and belong to the player:
// alone they never keep a game running, and Sofaro never ends them. Everything here is a rule, no process is opened.
internal sealed class BesideGame(TimeSpan? limit = null)
{
    // A game that restarts itself through its launcher ends first and comes back later. Steam from a cold start is estimated
    // at 10 to 20 s for that. Longer costs the player this time after a short run that leaves its launcher open.
    public static readonly TimeSpan ComeBack = TimeSpan.FromSeconds(30);

    // Such a restart comes right after the start, before the game shows anything. Whoever played longer has quit, and the
    // launcher that stays open says nothing. Two minutes leave room for a slow disk.
    public static readonly TimeSpan Early = TimeSpan.FromMinutes(2);

    // A game with Steam in it that was started by its own file asks Steam for a new start and ends, all within its first seconds.
    // Steam is open already then, so it comes sooner. A session below ten seconds counts as a start that failed anyway.
    public static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(10), Sooner = TimeSpan.FromSeconds(15);

    // Only these can start the game again.
    private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe", "EpicGamesLauncher.exe", "GalaxyClient.exe", "EADesktop.exe", "Origin.exe", "UbisoftConnect.exe", "upc.exe", "Battle.net.exe"
    };

    private static readonly HashSet<string> Others = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "chrome.exe", "msedge.exe", "msedgewebview2.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe",
        "steamwebhelper.exe", "steamservice.exe", "gameoverlayui.exe", "EpicWebHelper.exe", "GalaxyClient Helper.exe",
        "Discord.exe", "Playnite.DesktopApp.exe", "Playnite.FullscreenApp.exe"
    };

    private long? began, left; // Since when the game runs, and since when only a launcher is there.
    private bool stopped, soon;

    public TimeSpan Limit => soon && Sooner < (limit ?? ComeBack) ? Sooner : limit ?? ComeBack;

    // The launcher was open before the game.
    public void Soon() => soon = true;

    public static bool HasSteam(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "steam_api*.dll", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive })
                .Any(file => Path.GetFileNameWithoutExtension(file).ToLowerInvariant() is "steam_api" or "steam_api64");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    public static bool Listed(string path) => Path.GetFileName(path) is var name && (Launchers.Contains(name) || Others.Contains(name));

    // An entry can be one of these programs itself, for example a web app in a browser. Then it counts as every other game.
    public static Role Of(Game game, string path)
    {
        // Whatever a web page opens, the program of the service or an installer, is not the app. The pointer never works in it, and the app ends without it.
        if (WebApps.Is(game.Id)) return string.Equals(Path.GetFileName(path), WebApps.ProgramOf(game.Id), StringComparison.OrdinalIgnoreCase) ? Role.Game : Role.Other;
        if (!Listed(path) || WindowsGameTracker.Matches(game, path) ||
            string.Equals(Path.GetFileName(path), Path.GetFileName(game.Executable), StringComparison.OrdinalIgnoreCase)) return Role.Game;
        return Launchers.Contains(Path.GetFileName(path)) ? Role.Launcher : Role.Other;
    }

    // Browsers and launchers run small programs of their own beside them, for example Firefox its crashhelper.exe.
    // The games of a launcher can lie in the same folder.
    public static bool Helper(string path, IEnumerable<string> others) => others.Any(other =>
        Path.GetDirectoryName(other) is { } folder && WindowsGameTracker.Inside(folder, path) &&
        !WindowsGameTracker.Inside(Path.Combine(folder, "steamapps"), path) && !WindowsGameTracker.Inside(Path.Combine(folder, "games"), path));

    // The launchers are those that still ran when the program was created. Name and folder can be new: a copy of the game
    // restarts as the one that the launcher installed.
    public bool CameBack(Game game, string path, DateTimeOffset created, DateTimeOffset exit, IReadOnlyCollection<string> launchers) =>
        launchers.Count > 0 && created <= exit + Limit && (WindowsGameTracker.Matches(game, path) ||
        !Helper(path, launchers) && !WindowsGameTracker.Inside(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path));

    // now is milliseconds of a steady clock, so a clock that is set back cannot make the wait longer.
    public RunState Look(bool game, bool launcher, long now)
    {
        if (game)
        {
            // Back again counts as a new start.
            if (left != null) began = null;
            began ??= now;
            (left, stopped) = (null, false);
            return RunState.Runs;
        }
        left ??= now;
        bool early = began == null || left - began < Early.TotalMilliseconds;
        return launcher && early && !stopped && now - left < Limit.TotalMilliseconds ? RunState.Waits : RunState.Ended;
    }

    // The player does not want to wait. False when there is no wait.
    public bool Stop() => stopped |= left != null;

    public void Reset()
    {
        began = left = null;
        stopped = soon = false;
    }
}
