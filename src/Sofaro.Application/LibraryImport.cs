using Sofaro.Core;

namespace Sofaro.Application;

// One line for the settings: how many games a source has now, or what went wrong.
public sealed record SourceReport(string Source, int Games, string? Problem, bool Unfinished = false);

public sealed record ImportResult(bool Changed, SourceReport[] Reports);

// Asks every source, one after the other, and saves each result on its own. Runs on a worker.
// Earlier lives as long as the book.
public sealed class LibraryImport(LibraryBook book, TimeProvider clock, Func<string> newId, EarlierMarks? earlier = null)
{
    public ImportResult Run(IEnumerable<IGameSource> sources, CancellationToken stop)
    {
        bool changed = false;
        List<SourceReport> reports = [];
        HashSet<(string Source, string Key)> named = []; // What the launchers had in their lists before the folders were searched.
        SourceResult? local = null;
        foreach (var source in sources)
        {
            if (stop.IsCancellationRequested) break;
            try
            {
                // Reading takes long and holds nothing. Only the comparison needs the newest library.
                // Half a search can still name games that are there. The merge marks none as missing then.
                var found = Clean(source.Read(stop));
                var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
                var (news, problem) = Take(found, today);
                changed |= news;
                if (found.Source == LibrarySources.Local) local = found;
                else if (local == null) named.UnionWith(found.Games.Where(g => g.Title.Length > 0).Select(g => ApartPair.Name(g.Source, g.SourceKey)));
                reports.Add(new(found.Source, found.Games.Count(g => g.State == InstallState.Ready), found.Problem == null || problem == null ? found.Problem ?? problem : $"{found.Problem} {problem}", found.Unfinished));
            }
            // One broken source must not hold up the others or end Sofaro.
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                reports.Add(new(source.Name, 0, error.Message));
            }
        }
        // A round that was cut off before the folders joins nothing. The next one does.
        try
        {
            if (local is { } lying)
            {
                List<string> bad = [];
                var (joined, problem) = book.Take(library => FolderJoins.Step(library, lying, named, DateOnly.FromDateTime(clock.GetLocalNow().DateTime), newId), bad);
                changed |= joined;
                if (bad.Count > 0 || problem != null) reports.Add(new("folders", 0, $"{(bad.Count > 0 ? LibraryBook.NotSaved(bad) : "")} {problem}".Trim()));
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { reports.Add(new("folders", 0, error.Message)); }
        return new(changed, [.. reports]);
    }

    // One bad game does not hide the others.
    private (bool Changed, string? Problem) Take(SourceResult found, DateOnly today)
    {
        List<string> bad = [];
        var before = book.Now;
        var (changed, problem) = book.Take(library => LibraryMerge.Merge(library, found, today, newId, earlier), bad);
        if (changed) earlier?.Note(before, book.Now);
        return bad.Count == 0 ? (changed, problem) : (changed, $"{LibraryBook.NotSaved(bad)} {problem}".Trim());
    }

    // Windows allows names with half a sign. The file stores something else for them, so such a folder would look new at every start.
    private static bool Survives(string? key) => key == null || System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(key)) == key;

    // What is missing is not judged here: the store names such a game.
    private static IEnumerable<string?> Paths(FoundGame game) => [game.SourceKey, game.Folder, .. game.Launch is { } launch
        ? new[] { launch.Program, launch.ProcessName }.Concat(launch.Arguments ?? []).Concat(launch.Exclude ?? []) : []];

    // The one place where text from outside comes in. The key is the way to the game and stays as it is.
    private static SourceResult Clean(SourceResult found)
    {
        var games = found.Games.Where(game => Paths(game).All(Survives)).Select(game => game with
        {
            Title = PlainText.Clean(game.Title)!, Console = PlainText.Clean(game.Console), Genre = PlainText.Clean(game.Genre), Mark = PlainText.Clean(game.Mark)
        }).ToArray();
        int bad = found.Games.Length - games.Length;
        return found with { Games = games, Problem = bad == 0 ? found.Problem : $"{found.Problem} {bad} with a name that is no text cannot be used.".Trim() };
    }
}
