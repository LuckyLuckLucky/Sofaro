using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Trailers;

namespace Sofaro.Shell;

// Trailers of Steam that stay on this PC. They are loaded after everything else, one search at a time and never beside a game or
// a trailer. Used only on the main thread.
internal sealed class KeepJob(string folder, TrailerShelf shelf) : IDisposable
{
    private static readonly TimeSpan Later = TimeSpan.FromMinutes(30);
    private readonly Lazy<System.Net.Http.HttpClient> http = new(SteamTrailer.CreateClient);
    private TrailerKeeper? keeper;
    private CancellationTokenSource? stop;
    private Task<KeepResult>? run;
    private Task cleaning = Task.CompletedTask;
    private LibraryView? asked, swept;
    private long finished;
    private bool again;

    internal string? Problem { get; private set; }
    internal (int Count, long Bytes)? Kept => shelf.Count + shelf.Loose.Count == 0 ? null : (shelf.Count + shelf.Loose.Count, shelf.Bytes + shelf.Loose.Bytes);
    internal string? Find(IEnumerable<string> ids) => shelf.Find(ids);
    internal SteamTrailer? Open(string id, Func<string, bool, ITrailerReader?> open) => shelf.Open(id, folder, open);

    // Once per frame.
    internal void Poll(bool allowed, LibraryView view)
    {
        if (run == null)
        {
            if (allowed && cleaning.IsCompleted && (!ReferenceEquals(asked, view) || again && TimeProvider.System.GetElapsedTime(finished) >= Later)) Start(view);
            return;
        }
        if (!allowed) stop!.Cancel();
        if (!run.IsCompleted) return;
        stop!.Dispose();
        stop = null;
        finished = TimeProvider.System.GetTimestamp();
        // Stopped: go on with the rest as soon as it may.
        if (run.IsCanceled) asked = null;
        else if (run.IsFaulted) GD.PushError($"Keeping trailers failed: {run.Exception}");
        else
        {
            (again, Problem) = (run.Result.Left > 0, run.Result.Problem);
            GD.Print($"Trailers: {run.Result.Kept} kept, {run.Result.Left} later. {Problem} {run.Result.Detail}");
        }
        run = null;
    }

    private void Start(LibraryView view)
    {
        stop = new();
        asked = view;
        var token = stop.Token;
        run = Task.Run(() =>
        {
            keeper ??= new(http.Value, TimeProvider.System, shelf, folder);
            // A trailer that was kept before its game was joined into this one is found here too.
            return keeper.Run([.. view.OnlySteamTrailers().Where(one => !shelf.Holds(one.Address, view.Parts(one.Id)))], token);
        }, token);
    }

    // Once per frame, after a search that went through: only then the library knows what is gone. Needs no internet.
    internal void Sweep(LibraryView view)
    {
        if (run != null || !cleaning.IsCompleted || ReferenceEquals(swept, view)) return;
        swept = view;
        // Without any game nothing was found yet. Those of a hidden launcher are still there, so their trailers stay.
        if (view.Library.Games.Length == 0) return;
        Work(() =>
        {
            int went = shelf.Sweep(LibraryGames.Here(view.All).SelectMany(view.Parts), DateOnly.FromDateTime(DateTime.UtcNow));
            if (went > 0) GD.Print($"Trailers: {went} deleted, their games have been gone for a month");
        });
    }

    // It cannot be played. The next search loads it again.
    internal void Drop(string id) => Clean(() => shelf.Drop(id));

    internal void DeleteAll()
    {
        stop?.Cancel();
        Problem = null;
        var loading = run;
        Clean(() =>
        {
            try { loading?.Wait(); }
            catch (AggregateException) { }
            shelf.DeleteAll();
        });
    }

    private void Clean(Action work)
    {
        asked = null;
        Work(work);
    }

    private void Work(Action work) =>
        cleaning = cleaning.ContinueWith(_ =>
        {
            try { work(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { GD.PushError($"Trailers: {error.Message}"); }
        }, TaskScheduler.Default);

    public void Dispose()
    {
        if (run is { IsCompleted: false }) stop!.Cancel();
        try { Task.WaitAll([run ?? Task.CompletedTask, cleaning], TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        if (http.IsValueCreated) http.Value.Dispose();
    }
}
