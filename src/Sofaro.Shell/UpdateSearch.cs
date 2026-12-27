using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Updates;

namespace Sofaro.Shell;

/// <summary>Which games have an update, once a day for all of them, one after the other and never beside a game. For the list on home and the line that
/// tells of new ones. Used only on the main thread, except Found.</summary>
// Look asks about one game. Games: every game that can have one, those played last first.
internal sealed class UpdateSearch(string folder, Func<string, CancellationToken, Task<GameUpdate?>> look)
{
    private static readonly TimeSpan Every = TimeSpan.FromDays(1);
    private const int CalmMs = 20_000; // The start and the search for games have the disk first.
    private const long LineMs = 8000, LineWaitsMs = 600_000;
    private readonly Lazy<UpdatesFound> before = new(() => UpdatesFound.Read(folder));
    private volatile UpdatesFound? now;
    private CancellationTokenSource? stop;
    private Task<UpdatesFound?>? run;
    private readonly Dictionary<string, GameUpdate?> learned = new(StringComparer.Ordinal); // Since this search began.
    private long since;
    private (string Text, long Since, long? Shown)? line;

    // Read once from the disk, so the first question belongs on a worker.
    internal IReadOnlyDictionary<string, GameUpdate> Found => (now ?? before.Value).Found;

    // Once per frame. True: the list has changed.
    internal bool Poll(bool free, Func<string[]> games, Func<string, string> title)
    {
        long time = System.Environment.TickCount64;
        if (!free)
        {
            stop?.Cancel();
            since = time;
        }
        if (run is { IsCompleted: true } done)
        {
            (run, stop) = (null, null);
            since = time;
            if (done.IsFaulted) GD.PushError($"Updates of all games: {done.Exception!.InnerException!.GetType().Name}");
            if (!done.IsCompletedSuccessfully || done.Result is not { } seen) return false;
            var old = Found;
            var next = now = seen.With(learned);
            Keep(next);
            string[] fresh = [.. next.Found.Where(one => old.GetValueOrDefault(one.Key) is not { } known || known.Date < one.Value.Date).Select(one => one.Key)];
            if (fresh.Length > 0) line = (fresh.Length == 1 ? Say.It($"{title(fresh[0])} has an update") : Say.It($"{fresh.Length} games have an update"), time, null);
            return !old.Keys.ToHashSet().SetEquals(next.Found.Keys);
        }
        if (since == 0) since = time;
        if (!free || run != null || time - since < CalmMs) return false;
        // A clock that ran ahead once must not keep it from asking for years.
        if (DateTimeOffset.UtcNow - (now ?? before.Value).At is var age && age >= TimeSpan.Zero && age < Every) return false;
        var all = games();
        stop = new();
        learned.Clear();
        var token = stop.Token;
        run = Task.Run(() => Search(all, token));
        return false;
    }

    // Null: cut off. What was found so far is kept by the sources, so the next try is quick.
    private async Task<UpdatesFound?> Search(string[] games, CancellationToken token)
    {
        try
        {
            Dictionary<string, GameUpdate> found = new(StringComparer.Ordinal);
            foreach (var game in games)
            {
                if (await look(game, token).ConfigureAwait(false) is { } update) found[game] = update with { Notes = null };
                await Task.Delay(50, token).ConfigureAwait(false);
            }
            return new(DateTimeOffset.UtcNow, found);
        }
        catch (OperationCanceledException) { return null; }
    }

    // One after the other: a later one must neither meet a file that is still being written nor be overtaken by an older one.
    private Task keeping = Task.CompletedTask;
    private void Keep(UpdatesFound next) => keeping = keeping.ContinueWith(_ => next.Write(folder), TaskScheduler.Default);

    // Looked at by itself, or refused. True: the list has changed.
    internal bool Learn(string game, GameUpdate? update)
    {
        learned[game] = update == null ? null : update with { Notes = null };
        var old = now ?? before.Value;
        bool had = old.Found.ContainsKey(game);
        if (update == null && !had) return false;
        Dictionary<string, GameUpdate> found = new(old.Found, StringComparer.Ordinal);
        if (update == null) found.Remove(game);
        else found[game] = update with { Notes = null };
        var next = now = old with { Found = found };
        Keep(next);
        return had != (update != null);
    }

    // For some seconds after a search, where nothing else has to be said. Seen: it would really be on the screen.
    internal string? Line(bool seen)
    {
        if (line is not { } say || !seen) return null;
        long time = System.Environment.TickCount64;
        if (say.Shown == null && time - say.Since > LineWaitsMs || time - say.Shown > LineMs)
        {
            line = null;
            return null;
        }
        if (say.Shown == null) line = say with { Shown = time };
        return say.Text;
    }

    internal void End()
    {
        stop?.Cancel();
        try { Task.WaitAll([run ?? Task.CompletedTask, keeping], 1000); }
        catch (AggregateException) { }
    }
}
