using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Achievements;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// Looks up achievements beside the screens: of the game whose page is open, and of the one that was just played. Used only on the main
// thread. Nothing is read or asked while a game starts or runs, and what still goes on then is stopped.
internal sealed class AchievementWork(Desk desk) : IDisposable
{
    // Someone who goes through the pages of many games asks nobody about each of them.
    private const int CalmMs = 600;
    // Games and the programs behind them write once more while they close.
    private const int SettleMs = 2000;
    private const long LineMs = 8000, LineWaitsMs = 60_000;

    private sealed record Job(string Game, AchievementLook Look, KnownAchievements? Until)
    {
        // Left: the player went away before anybody was asked. What is asked already goes on, or its answer would be lost.
        internal readonly CancellationTokenSource Stop = new(), Left = new();
        internal Task Run = Task.CompletedTask;
        internal Task<Achievement[]>? News;
        // Until something is known, what was shown before. The row does not go away for a moment after a game.
        internal KnownAchievements? Now => Look.Looked ? Look.Now : Look.Now ?? Until;
    }

    private readonly List<Job> running = [];
    private Job? page, after;
    private (string Game, GameAchievements Here)? last; // What the files said at the last look, for the news.
    private (string Game, string Text, long Since, long? Shown)? line;

    // The page of this game is on the screen, also with the list over it. Called in every frame.
    internal KnownAchievements? Of(string game)
    {
        if (desk.Flow.State == LaunchState.Browsing && (page?.Game != game || page.Stop.IsCancellationRequested))
        {
            var until = page?.Game == game ? page.Now : null;
            Leave();
            page = after?.Game == game && !after.Stop.IsCancellationRequested ? after : Start(new(game, desk.Games.Achievements(game, desk.Settings.LookUpGames), until), Open);
        }
        return page?.Game == game ? page.Now : null;
    }

    // Another page. Coming back to this one looks again.
    internal void Leave()
    {
        page?.Left.Cancel();
        page = null;
    }

    // Of the page that is open. For the list.
    internal AchievementLook? Look => page?.Look;
    internal bool MayAsk => desk.Settings.MayAskAchievements && desk.Games.MayAskAchievements;
    // For what everybody may see without a key.
    internal bool MayLook => desk.Settings.LookUpGames && desk.Games.MayLookUp;

    private async Task Open(Job job)
    {
        await job.Look.First(job.Stop.Token).ConfigureAwait(false);
        using (var both = CancellationTokenSource.CreateLinkedTokenSource(job.Stop.Token, job.Left.Token))
            await Task.Delay(CalmMs, both.Token).ConfigureAwait(false);
        await job.Look.Ask(MayAsk, job.Stop.Token).ConfigureAwait(false);
    }

    // A game has ended and Sofaro is in front again.
    internal void Played(OpenSession session)
    {
        if (session.Returned == null || desk.Flow.State != LaunchState.Browsing) return;
        var game = desk.Games.View.Resolve(session.GameId);
        var started = session.Started ?? session.Requested;
        var before = last?.Game == game ? last.Value.Here : null;
        bool open = page?.Game == game;
        var job = new Job(game, desk.Games.Achievements(game, desk.Settings.LookUpGames), open ? page!.Now : null);
        after = Start(job, async one =>
        {
            await Task.Delay(SettleMs, one.Stop.Token).ConfigureAwait(false);
            await (one.News = one.Look.AfterGame(before, started, MayAsk, open, one.Stop.Token)).ConfigureAwait(false);
        });
        if (!open) return;
        Leave();
        page = after;
    }

    private Job Start(Job job, Func<Job, Task> work)
    {
        running.Add(job);
        job.Run = Quiet(work(job));
        return job;
    }

    // Only the kind of a mistake is written down: the text of one can hold an address, and addresses can hold a key.
    internal static async Task Quiet(Task work)
    {
        try { await work.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception error) { GD.PushError($"Achievements: {error.GetType().Name}"); }
    }

    // Messages over the running game

    private (string Game, CancellationTokenSource Stop)? watch;
    private readonly System.Collections.Concurrent.ConcurrentQueue<(Achievement[] Earned, GameAchievements All)> earned = new();
    private MessageWindow? window;

    private void Watch()
    {
        var plays = desk.Settings.PlayMessages && desk.App == null ? desk.Flow.Playing?.Game : null;
        if (plays != watch?.Game)
        {
            watch?.Stop.Cancel();
            watch = null;
            while (earned.TryDequeue(out _)) { }
            if (plays != null)
            {
                CancellationTokenSource stop = new();
                watch = (plays, stop);
                if (desk.Games.WatchAchievements(desk.Games.View.Resolve(plays), (list, all) => { if (!stop.IsCancellationRequested) earned.Enqueue((list, all)); }, stop.Token) is { } work) _ = Quiet(work);
            }
        }
        if (!OperatingSystem.IsWindows()) return;
        while (earned.TryDequeue(out var news))
        {
            window ??= new();
            foreach (var message in PlayMessages.Of(desk.Games.View.Title(desk.Games.View.Resolve(plays!)), news.Earned, news.All)) window.Show(message);
            desk.Sound.Earned();
        }
    }

    // Every frame.
    internal void Tick()
    {
        Watch();
        // Before anything else, or the news of the next session would be compared with nothing.
        if (page is { } open && open.Look.Here is { } here) last = (open.Game, AchievementNews.Baseline(last?.Game == open.Game ? last.Value.Here : null, here)!);
        if (desk.Flow.State != LaunchState.Browsing)
        {
            foreach (var job in running) job.Stop.Cancel();
            (after, line) = (null, null);
        }
        // The news do not wait for a slow service. Its question goes on, and a game that starts stops it too.
        running.RemoveAll(job => job.Run.IsCompleted && job.Look.Asks.IsCompleted);
        if (after is not { Run.IsCompleted: true } done) return;
        after = null;
        if (done.News is { IsCompletedSuccessfully: true, Result: var news } && AchievementNews.Line(news.Length) is { } text) line = (done.Game, text, System.Environment.TickCount64, null);
        if (done.Look.Here is { } now) last = (done.Game, AchievementNews.Baseline(last?.Game == done.Game ? last.Value.Here : null, now)!);
    }

    // "2 new achievements", for some seconds and only at their game. Seen: the line would really be on the screen.
    internal string? Line(bool seen)
    {
        if (line is not { } say || !seen || desk.List.Count == 0 || desk.List.Current.Id != say.Game) return null;
        long time = System.Environment.TickCount64;
        if (say.Shown == null && time - say.Since > LineWaitsMs || time - say.Shown > LineMs)
        {
            line = null;
            return null;
        }
        if (say.Shown == null) line = say with { Shown = time };
        return say.Text;
    }

    // Before the library, whose connection it uses.
    public void Dispose()
    {
        watch?.Stop.Cancel();
        if (OperatingSystem.IsWindows()) window?.Dispose();
        foreach (var job in running) job.Stop.Cancel();
        Task.WaitAll([.. running.Select(job => job.Run), .. running.Select(job => Quiet(job.Look.Asks))], TimeSpan.FromSeconds(1));
    }
}
