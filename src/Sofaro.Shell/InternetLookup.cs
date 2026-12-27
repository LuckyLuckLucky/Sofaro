using System.Collections.Concurrent;
using System.Globalization;
using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Facts;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Shell;

// Covers and facts from the internet, one search at a time and never beside a game. Used only on the main thread.
// Local gives the Steam id in the folder of a copied game.
internal sealed class InternetLookup(string folder, FactsFile facts, NamesFile names, Func<string, LibrarySnapshot, string?> local) : IDisposable
{
    private static readonly TimeSpan Later = TimeSpan.FromMinutes(30);
    private readonly ConcurrentQueue<string> found = new();
    private System.Net.Http.HttpClient? http;
    private GameLookup? lookup; // Remembers for the whole session which sources need a break.
    private CancellationTokenSource? stop;
    private Task<LookupResult>? run;
    private LibrarySnapshot? asked;
    private long finished;
    private bool again, news;

    // The player gave a key, so there is somebody new to ask.
    internal void Again() => asked = null;

    // Nothing is being searched, and nothing new waits.
    internal bool Rests(LibrarySnapshot library) => run == null && ReferenceEquals(asked, library);

    // Once per frame. Cover gets every game that has something new. True once after a search that found something.
    internal bool Poll(bool allowed, LibrarySnapshot library, Action<string> cover)
    {
        while (found.TryDequeue(out var id))
        {
            cover(id);
            news = true;
        }
        if (run == null)
        {
            if (allowed && (!ReferenceEquals(asked, library) || again && TimeProvider.System.GetElapsedTime(finished) >= Later)) Start(library);
            return false;
        }
        if (!allowed) stop!.Cancel();
        // The last finds can still be on their way to the queue.
        if (!run.IsCompleted || !found.IsEmpty) return false;
        Finish(run);
        bool changed = news;
        news = false;
        return changed;
    }

    // The texts follow the language of Sofaro, which is English so far. Asked for by the search and by what the player types.
    private GameLookup Lookup
    {
        get
        {
            lock (found) return lookup ??= new(http = GameLookup.CreateClient(), TimeProvider.System, folder, facts, StoreLocale.Of("en", Country()), OperatingSystem.IsWindows() ? new Platform.Windows.CredentialStore() : null, names);
        }
    }

    // The list of a console is on the disk after the first search. Online is the setting of the player: without it nobody is asked.
    internal Task<NameHit[]?> Typed(string console, string text, bool online, CancellationToken stop) => Task.Run(() => Lookup.Typed(console, text, online, stop), stop);

    private void Start(LibrarySnapshot library)
    {
        stop = new();
        asked = library;
        var token = stop.Token;
        run = Task.Run(() =>
        {
            var choices = library.Choices.ToDictionary(choice => choice.Key);
            return Lookup.Run(LookupPlan.Of(library, at => local(at, library)), found.Enqueue, token, id => choices.GetValueOrDefault(new(id, DatabaseSources.Igdb)));
        }, token);
    }

    private void Finish(Task<LookupResult> done)
    {
        stop!.Dispose();
        stop = null;
        run = null;
        finished = TimeProvider.System.GetTimestamp();
        again = !done.IsCompletedSuccessfully || done.Result.Later > 0;
        // Stopped for a game: go on with the rest right after it.
        if (done.IsCanceled) asked = null;
        else if (done.IsFaulted) GD.PushError($"Looking up games failed: {done.Exception}");
        else
        {
            var result = done.Result;
            GD.Print($"Looked up: {result.Covers} covers, {result.Facts} facts, {result.Later} later");
            foreach (var problem in result.Problems) GD.Print($"Look up: {problem}");
        }
    }

    // The country decides which games the store shows.
    private static string Country()
    {
        try { return RegionInfo.CurrentRegion.TwoLetterISORegionName; }
        catch (ArgumentException) { return ""; }
    }

    public void Dispose()
    {
        stop?.Cancel();
        // What was found is saved at the end of the search.
        try { run?.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        http?.Dispose();
    }
}
