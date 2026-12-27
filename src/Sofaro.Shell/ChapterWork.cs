using Sofaro.Core;
using Sofaro.Integrations.Emulation;
using Sofaro.Integrations.Lumen;

namespace Sofaro.Shell;

// What the chapters of a game need from the disk and from the whole library. Read beside the screen, for the game whose page is open, and it stops with it.
internal sealed class ChapterWork(Desk desk)
{
    // Someone who goes through the pages of many games reads nothing for each of them.
    private const int CalmMs = 400;
    private const int MostFiles = 200_000;

    internal sealed record Read(PlaySpan[] Sessions, (string Label, string Value)[] Place, (string Id, string Title)[] Alike, IReadOnlyDictionary<string, string> Covers);

    private (string Game, LibraryView View, int Sessions, CancellationTokenSource Stop, Task<Read> Work)? open; // Sessions: how many the log has. The page stays open while the game is played.

    // Null until it is known. Called in every frame.
    internal Read? Of(Game game)
    {
        var (view, played) = (desk.Games.View, desk.Sessions.History.Sessions);
        if (open is not { } now || now.Game != game.Id || !ReferenceEquals(now.View, view) || now.Sessions != played)
        {
            Leave();
            CancellationTokenSource stop = new();
            var (folder, profile, emulated) = (desk.Folder, desk.Games.Profiles.Active.Id, desk.Games.IsEmulated(game));
            open = now = (game.Id, view, played, stop, Task.Run(async () =>
            {
                await Task.Delay(CalmMs, stop.Token).ConfigureAwait(false);
                return Look(game, view, folder, profile, emulated, stop.Token);
            }));
        }
        return now.Work.IsCompletedSuccessfully ? now.Work.Result : null;
    }

    internal void Leave()
    {
        open?.Stop.Cancel();
        open = null;
    }

    private static Read Look(Game game, LibraryView view, string folder, string profile, bool emulated, CancellationToken stop)
    {
        PlaySpan[] sessions = [];
        try
        {
            var own = new SessionFiles(folder) { Profile = profile }.Spans().Select(session => session with { Game = view.Owner(session.Game) });
            var (old, _) = PlayStats.Place(view.Old(OldSessions.Kept(folder)), view.Undated);
            sessions = [.. old.Concat(own).Where(session => session.Game == game.Id)];
        }
        // Another program holds the log. The hours in all are known all the same.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        stop.ThrowIfCancellationRequested();
        var alike = AlikeGames.Of(game, view.Games.Games);
        return new(sessions, [.. Place(game, view, emulated, stop)], alike,
            alike.Select(one => (one.Id, File: CoverWorker.Files(folder, view.Covers(one.Id)).FirstOrDefault().Path)).Where(one => one.File != null).ToDictionary(one => one.Id, one => one.File, StringComparer.Ordinal));
    }

    private static IEnumerable<(string, string)> Place(Game game, LibraryView view, bool emulated, CancellationToken stop)
    {
        // The file of an emulated game is what the player knows, not the folder of the emulator. Of several copies the one that starts.
        string? place = emulated ? LibraryGames.Emulated(view.Library, game.Id)?.SourceKey : game.InstallFolder;
        if (!string.IsNullOrEmpty(place) && Path.IsPathFullyQualified(place))
        {
            if (emulated) yield return (Say.It("File"), Path.GetFileName(place));
            yield return (Say.It("Folder"), (emulated ? Path.GetDirectoryName(place) : null) ?? place);
            if (Size(place, stop) is > 0 and var size) yield return (Say.It("Size"), Bytes(size));
        }
        if (emulated && game.Executable != "") yield return (Say.It("Emulator"), EmulationData.Load().Emulators.FirstOrDefault(one => one.Programs.Any(program => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(program, Path.GetFileName(game.Executable))))?.Name ?? Path.GetFileNameWithoutExtension(game.Executable));
        if (view.Library.Games.FirstOrDefault(one => one.Id == game.Id)?.Added is { } added) yield return (Say.It("In Sofaro since"), added.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
    }

    // Files that only name other files. Their own size says nothing about the game.
    private static readonly string[] Lists = [".cue", ".m3u", ".gdi", ".ccd"];
    // Counted once until Sofaro ends: a folder can hold thousands of files, on a disk that sleeps.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> sizes = new(StringComparer.OrdinalIgnoreCase);

    private static long? Size(string place, CancellationToken stop)
    {
        if (Lists.Contains(Path.GetExtension(place), StringComparer.OrdinalIgnoreCase)) return null;
        if (sizes.TryGetValue(place, out long known)) return known;
        if (Count(place, stop) is not { } size) return null;
        return sizes[place] = size;
    }

    // Null when it cannot be said: a wrong size would be worse than none.
    private static long? Count(string place, CancellationToken stop)
    {
        try
        {
            if (File.Exists(place)) return new FileInfo(place).Length;
            if (!Directory.Exists(place)) return null;
            long all = 0;
            int seen = 0;
            foreach (var file in new DirectoryInfo(place).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }))
            {
                stop.ThrowIfCancellationRequested();
                if (++seen > MostFiles) return null;
                all += file.Length;
            }
            return all;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string Bytes(long size) => size switch
    {
        >= 10L << 30 => Number(size / (double)(1L << 30), "F0") + " GB",
        >= 1L << 30 => Number(size / (double)(1L << 30), "F1") + " GB",
        >= 1L << 20 => Number(size / (double)(1L << 20), "F0") + " MB",
        _ => Number(Math.Max(1, size >> 10), "F0") + " KB"
    };

    private static string Number(double value, string format) => value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
}
