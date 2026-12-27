using System.Security.Cryptography;
using Sofaro.Core;

namespace Sofaro.Integrations.Local;

// Games that lie in ordinary folders. Roots are the folders to search, known the folders of the local games already stored,
// and real gives the true path of a folder behind links. Nothing in a game folder is ever changed.
public sealed class LocalGames(Func<GameRoots> roots, Func<string[]> known, Func<string, string> real, TimeProvider time) : IGameSource
{
    public string Name => LibrarySources.Local;

    private const int MarkedBytes = 1024 * 1024;
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(60);

    // For the player who corrects the choice. A folder that cannot be read has no programs.
    public static string[] Programs(string folder, CancellationToken stop)
    {
        try { return Directory.Exists(folder) ? GameProgram.All(folder, 20, stop) : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { return []; }
    }

    // For the suggestions of the options, which are made while the player presses. So it only looks at the names and never at the drive.
    public static string TitleOf(string folder, string found)
    {
        var name = Path.GetFileName(folder);
        var shorter = new[] { GameTitle.WithoutNumber(name), GameTitle.WithoutEnding(name)?.Name };
        return GameTitle.Clean(shorter.FirstOrDefault(s => s != null && GameTitle.Plain(GameTitle.Clean(s, [])) == GameTitle.Plain(found)) ?? name, []);
    }

    // Some copies lie in "Hades II-691/Hades II". The number is only the place in somebody's list, and the folder inside proves it.
    // Without such a folder it can belong to the name ("Area-51"), and so can a year ("Big Football-2015").
    // Others end with the site they come from. Then the folder also holds a link to that site.
    private static string NameOf(string folder)
    {
        var name = Path.GetFileName(folder);
        try
        {
            if (GameTitle.WithoutNumber(name) is { } shorter && Holds(shorter)) return shorter;
            if (GameTitle.WithoutEnding(name) is var (title, site) && Holds(title) && Directory.EnumerateFiles(folder, "*.url")
                .Any(link => GameTitle.Plain(Path.GetFileNameWithoutExtension(link)).StartsWith(GameTitle.Plain(site), StringComparison.Ordinal))) return title;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return name;

        bool Holds(string title) => Directory.EnumerateDirectories(folder).Any(inner => GameTitle.Plain(Path.GetFileName(inner)) == GameTitle.Plain(title));
    }

    public SourceResult Read(CancellationToken stop)
    {
        var games = new Dictionary<string, FoundGame>(StringComparer.OrdinalIgnoreCase);
        List<string> problems = [];
        try
        {
            var search = roots();
            problems.AddRange(search.Problems);
            var all = search.Folders.Select(root => root.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var root in search.Folders) ReadRoot(root, all, games, problems, stop);
            // Without its drive a game is not gone, it is only not there now.
            foreach (var folder in known())
                if (!games.ContainsKey(folder) && !Directory.Exists(Path.GetPathRoot(folder)))
                    games[folder] = new(LibrarySources.Local, folder, "", folder, InstallState.Offline);
        }
        catch (OperationCanceledException) { return Result(false); }
        return Result(problems.Count == 0);

        SourceResult Result(bool complete) => new(LibrarySources.Local, complete, [.. games.Values],
            problems.Count == 0 ? null : string.Join(" ", problems), Unfinished: games.Values.Any(game => game.State == InstallState.Partial));
    }

    // All: a folder in which games are searched is no game itself.
    private void ReadRoot(GameRoot root, HashSet<string> all, Dictionary<string, FoundGame> games, List<string> problems, CancellationToken stop)
    {
        string[] folders;
        try
        {
            folders = [.. Directory.GetDirectories(root.Folder).Where(folder => !GameFolders.IsNoGame(folder) && !all.Contains(folder) && root.Skip?.Contains(folder, StringComparer.OrdinalIgnoreCase) != true).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problems.Add($"{root.Folder} could not be read.");
            return;
        }
        var endings = GameTitle.SharedEndings(folders.Select(folder => Path.GetFileName(folder)));
        foreach (var folder in folders)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                if (ReadGame(folder, root.Console, endings, stop) is { } game) games.TryAdd(game.SourceKey, game);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{folder} could not be read.");
            }
        }
    }

    private FoundGame? ReadGame(string folder, string console, string[] endings, CancellationToken stop)
    {
        var key = real(folder);
        // Behind a link it can be a game of Steam. That one starts through Steam.
        if (key.Split('\\', '/').Contains("steamapps", StringComparer.OrdinalIgnoreCase)) return null;
        if (GameProgram.Choose(key, stop) is not { } program) return null;
        var title = program.Title ?? GameTitle.Clean(NameOf(folder), endings);
        var launch = new FoundLaunch(program.Path, program.Arguments);
        var (mark, held) = Mark(program.Path, key);
        return mark != null
            ? new(LibrarySources.Local, key, title, key, InstallState.Ready, launch, console, Mark: mark)
            : new(LibrarySources.Local, key, title, key, InstallState.Partial, launch, console, Held: held);
    }

    // Recognises the same game in another folder. Null while the program is still being copied.
    // The program alone is not enough: some kits give every game the same one. Held: only another file is still being written.
    private (string? Mark, bool Held) Mark(string program, string folder)
    {
        if (time.GetUtcNow().UtcDateTime - File.GetLastWriteTimeUtc(program) is var age && age >= TimeSpan.Zero && age < Settled) return default;
        FileStream file;
        // Fails while somebody still writes to it. A running game does not matter.
        try { file = new(program, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return default; }
        using (file)
        {
            // The program often comes first, and the large files take an hour.
            var largest = Largest(folder, program);
            if (largest.Any(one => CopyInProgress.Of(one, time.GetUtcNow().UtcDateTime))) return (null, true);
            var start = new byte[Math.Min(file.Length, MarkedBytes)];
            file.ReadExactly(start);
            return ($"{Path.GetFileName(program).ToLowerInvariant()}|{file.Length}|{Convert.ToHexString(SHA256.HashData(start))}|{Sizes(folder, largest)}", false);
        }
    }

    private static string Below(string folder, FileInfo file) => Path.GetRelativePath(folder, file.FullName).ToLowerInvariant();

    // The three largest other files near the program. Saves and logs change while playing.
    private static FileInfo[] Largest(string folder, string program)
    {
        var near = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, AttributesToSkip = FileAttributes.ReparsePoint };
        return [.. new DirectoryInfo(folder).EnumerateFiles("*", near).Select(file => (File: file, Name: Below(folder, file)))
            .Where(one => !one.Name.Contains("save") && !one.Name.Contains("log") && !one.File.FullName.Equals(Path.GetFullPath(program), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(one => one.File.Length).ThenBy(one => one.Name, StringComparer.Ordinal).Take(3).Select(one => one.File)];
    }

    // Their names and sizes, as they stand in the library since its first day.
    private static string Sizes(string folder, FileInfo[] files) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('|', files.Select(file => (Name: Below(folder, file), file.Length))))))[..16];
}
