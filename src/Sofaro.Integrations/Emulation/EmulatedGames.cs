using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Sofaro.Core;
using Sofaro.Integrations.Local;

namespace Sofaro.Integrations.Emulation;

// Games for emulators, in one folder per console. The folder says which console it is. A file that says for certain that it is for another one goes there,
// and only such a file counts when it lies in no folder of a console.
// Roots hold the console folders, known are the source keys of the emulated games already stored, real gives the true path of a folder
// behind links. Nothing is ever written there. Remembered is where Sofaro keeps what the files have said.
public sealed partial class EmulatedGames(EmulationData data, Func<FoundFolders> roots, Func<FoundEmulators> emulators, Func<string[]> known,
    Func<string, string> real, string? remembered = null) : IGameSource
{
    public const string Source = LibrarySources.Emulated;
    private const int Deepest = 8;

    // Path is the file, or the folder of a folder game. Start is what the emulator opens.
    private HashSet<string> before = [];
    private bool unfinished;
    private readonly SeenConsoles seen = new(remembered);

    private sealed record Found(string Path, string Start, long Size, string Subfolder, FolderGame? Folder = null, bool Installed = false, bool Written = false);

    // A smaller file is there in a moment, and the lists of discs are such files.
    private const long Small = 64 << 10;

    public SourceResult Read(CancellationToken stop)
    {
        var games = new Dictionary<string, FoundGame>(StringComparer.OrdinalIgnoreCase);
        List<string> problems = [];
        unfinished = false;
        try
        {
            var search = emulators();
            var installed = search.All;
            problems.AddRange(search.Problems);
            before = known().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (system, files) in Collect(installed, problems, stop))
                foreach (var game in Games(system, files, installed, problems, stop)) games.TryAdd(game.SourceKey, game);
            // Without its drive a game is not gone, it is only not there now.
            foreach (var key in before)
                if (!games.ContainsKey(key) && !Directory.Exists(Path.GetPathRoot(key)))
                    games[key] = new(Source, key, "", Path.GetDirectoryName(key) ?? key, InstallState.Offline);
        }
        catch (OperationCanceledException)
        {
            seen.Save(false);
            return Result(false);
        }
        seen.Save(problems.Count == 0);
        return Result(problems.Count == 0);

        SourceResult Result(bool complete) => new(Source, complete, [.. games.Values], problems.Count == 0 ? null : string.Join(" ", problems), Unfinished: unfinished);
    }

    // All files of a console, also from several roots, because titles are told apart per console.
    private Dictionary<ConsoleInfo, List<Found>> Collect(InstalledEmulator[] installed, List<string> problems, CancellationToken stop)
    {
        var all = new Dictionary<ConsoleInfo, List<Found>>(ReferenceEqualityComparer.Instance);
        var entered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var together = new Dictionary<string, ConsoleInfo>(StringComparer.OrdinalIgnoreCase); // Files that go to another console because their list does.
        seen.Remember(); // Looking for the folders asks files too.
        var search = roots();
        if (search.Problem != null) problems.Add(search.Problem);
        foreach (var root in search.Folders)
        {
            string[] folders;
            try { folders = [.. Directory.GetDirectories(root).Order(StringComparer.OrdinalIgnoreCase)]; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{root} could not be read.");
                continue;
            }
            foreach (var folder in folders)
                if (data.System(Path.GetFileName(folder)) is { } system) Enter(system, folder, false);
            Loose(root);
        }
        foreach (var system in data.Systems.Where(system => system.GameFolder != null))
            foreach (var start in system.Start)
                if (installed.FirstOrDefault(e => e.Info.Name == start.Emulator)?.InstalledFolder is { } folder && Directory.Exists(folder)) Enter(system, folder, true);
        return all;

        List<Found> Of(ConsoleInfo system) => all.TryGetValue(system, out var files) ? files : all[system] = [];

        void Enter(ConsoleInfo system, string folder, bool own)
        {
            var path = real(folder);
            if (entered.Add(path)) Walk(system, new(path), "", 0, own);
        }

        // The console of a file that lies in the folder of another one, or of none. Null: it says nothing, or that console has no games with this ending.
        ConsoleInfo? Says(FileInfo file, string extension) =>
            (extension == "zip" || data.IsEnding(extension)) && seen.Of(file) is { } name && data.System(name) is { } said && (extension == "zip" || said.Extensions.Contains(extension)) &&
            !said.IsSkipped(Path.GetFileNameWithoutExtension(file.Name)) ? said : null;

        // A list, its discs and their tracks are one game, and a track of music says nothing itself. A list lies beside its parts or above them, so it is
        // asked before they are. System: the console of this folder, null when it is of none.
        void Together(ConsoleInfo? system, IEnumerable<FileInfo> files)
        {
            foreach (var list in files.Where(file => file.Length > 0 && file.Name[0] != '.' && GameParts.IsList(file.Name)).OrderBy(file => EmulationData.Extension(file.Name) is "m3u" or "m3u8" ? 0 : 1))
            {
                if (together.ContainsKey(list.FullName) || Says(list, EmulationData.Extension(list.Name)) is not { } said || system != null && EmulationData.IsFamily(said.Name, system.Name)) continue;
                together[list.FullName] = said;
                try { foreach (var part in GameParts.Members(list.FullName)) together.TryAdd(part, said); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // It could be read a moment ago. The next search does it.
            }
        }

        void Loose(string root)
        {
            try
            {
                var loose = LooseGames.Files(data, root).ToArray();
                Together(null, loose.Select(one => one.File));
                foreach (var (file, below) in loose)
                {
                    stop.ThrowIfCancellationRequested();
                    // Half of a game can say already what it is.
                    bool written = file.Length > Small && CopyInProgress.Of(file, DateTime.UtcNow);
                    if ((together.GetValueOrDefault(file.FullName) ?? Says(file, EmulationData.Extension(file.Name))) is { } system && entered.Add(file.FullName)) Of(system).Add(new(file.FullName, file.FullName, file.Length, below, Written: written));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problems.Add($"{root} could not be read."); }
        }

        void Walk(ConsoleInfo system, DirectoryInfo folder, string below, int depth, bool own)
        {
            stop.ThrowIfCancellationRequested();
            FileSystemInfo[] entries;
            FolderGame? whole;
            try
            {
                // The folder of the console itself is never a game.
                whole = depth == 0 || system.GameFolder == null ? null : FolderGame.Read(folder.FullName, system.GameFolder);
                // The size comes with the list, so thousands of files need no second question to the disk.
                entries = whole != null ? [] : [.. folder.GetFileSystemInfos().OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)];
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{folder.FullName} could not be read.");
                return;
            }
            var sibling = data.Sibling(system);
            if (whole != null)
            {
                if (!system.IsSkipped(folder.Name)) Of(system).Add(new(folder.FullName, whole.File, SizeOf(whole.File), Path.GetDirectoryName(below) ?? "", whole, own, Written: !before.Contains(folder.FullName) && IsWritten(folder, whole.File)));
                return;
            }
            if (!own) Together(system, entries.OfType<FileInfo>());
            foreach (var entry in entries)
                if (entry is FileInfo file)
                {
                    // Save files and pictures lie between the games. An empty file is a copy that has just begun.
                    var extension = EmulationData.Extension(file.Name);
                    if (file.Name[0] == '.' || system.IsSkipped(Path.GetFileNameWithoutExtension(file.Name))) continue;
                    bool fits = system.Extensions.Contains(extension) || data.Archives.Contains(extension) || sibling?.Extensions.Contains(extension) == true;
                    // What the emulator has installed itself is for its console.
                    var other = own || file.Length == 0 ? null : together.TryGetValue(file.FullName, out var one) ? one : Says(file, extension) is not { } said || EmulationData.IsFamily(said.Name, system.Name) ? null : said;
                    if (!fits && other == null) continue;
                    bool written = file.Length is 0 or > Small && CopyInProgress.Of(file, DateTime.UtcNow);
                    if (written || file.Length > 0) Of(other ?? (sibling == null ? system : Whose(system, sibling, file, extension))).Add(new(file.FullName, file.FullName, file.Length, below, Written: written));
                }
                else if (depth < Deepest && !IsForeign(entry))
                {
                    var inner = data.System(entry.Name) is { Inside: { } outer } nested && outer == system.Name ? nested : system;
                    Walk(inner, (DirectoryInfo)entry, inner == system ? Path.Combine(below, entry.Name) : "", inner == system ? depth + 1 : 0, own);
                }
        }
    }

    // Two consoles whose games lie in one folder most of the time: the ending tells them apart, in a .zip the one inside of it. Where it says nothing the folder counts.
    private static ConsoleInfo Whose(ConsoleInfo system, ConsoleInfo sibling, FileInfo file, string extension)
    {
        string[] endings = extension == "zip" ? Inside(file) : [extension];
        return endings.Any(sibling.Own!.Contains) && !endings.Any(system.Own!.Contains) ? sibling : system;
    }

    // Only the list at the end of the archive is read, and once for each file: every search asks again.
    private static readonly ConcurrentDictionary<(string, long, DateTime), string[]> Looked = new();
    private static string[] Inside(FileInfo file)
    {
        var key = (file.FullName, file.Length, file.LastWriteTimeUtc);
        if (Looked.TryGetValue(key, out var known)) return known;
        if (GameParts.IsInCloud(file)) return [];
        try
        {
            using var zip = ZipFile.OpenRead(file.FullName);
            return Looked[key] = [.. zip.Entries.Select(entry => EmulationData.Extension(entry.Name)).Distinct()];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException) { return []; }
    }

    // "_Originale", "_Archiv": copies put aside. A link can lead back up.
    internal static bool IsForeign(FileSystemInfo folder) => folder.Name[0] is '_' or '.' or '$' || folder.Attributes.HasFlag(FileAttributes.System) ||
        folder.Attributes.HasFlag(FileAttributes.ReparsePoint) && folder.LinkTarget != null;

    // A game that is a folder has its start file long before its data. Only one that came a moment ago is looked through.
    private static bool IsWritten(DirectoryInfo folder, string start)
    {
        try
        {
            var now = DateTime.UtcNow;
            if (now - folder.CreationTimeUtc is var age && age >= CopyInProgress.Fresh) return false;
            var near = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, AttributesToSkip = FileAttributes.ReparsePoint };
            return folder.EnumerateFiles("*", near).OrderByDescending(file => file.Length).Take(3).Append(new(start)).Any(file => CopyInProgress.Of(file, now));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static long SizeOf(string file)
    {
        try { return new FileInfo(file).Length; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static bool Waits(Found game, string[] written) => written.Any(file => file.Equals(game.Path, StringComparison.OrdinalIgnoreCase) ||
        game.Folder == null && GameParts.Belonging([game.Path, file], _ => { }).Contains(file));

    private IEnumerable<FoundGame> Games(ConsoleInfo system, List<Found> files, InstalledEmulator[] installed, List<string> problems, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var parts = GameParts.Belonging([.. files.Where(file => file.Folder == null).Select(file => file.Path)],
            list => problems.Add($"{list} could not be read."));
        // The same game in the game folder and installed in the emulator is one game.
        var ids = files.Where(file => file.Installed).Select(file => file.Folder?.Id).OfType<string>().ToHashSet();
        var games = files.Where(file => !parts.Contains(file.Path) && (file.Installed || file.Folder?.Id is not { } id || !ids.Contains(id))).ToArray();

        // A game nobody knows yet, and it or a part of it is still being written: it comes with a later search. What was a game before stays one.
        if (files.Where(file => file.Written).Select(file => file.Path).ToArray() is { Length: > 0 } written && games.Where(game => !before.Contains(game.Path) && Waits(game, written)).ToHashSet() is { Count: > 0 } waiting)
        {
            unfinished = true;
            games = [.. games.Where(game => !waiting.Contains(game))];
        }

        var arcade = ArcadeTitles(system, games, installed, out bool whole);
        var titles = EmulatedTitle.Apart([.. games.Select(game => Name(game, arcade))]);
        for (int i = 0; i < games.Length; i++)
        {
            stop.ThrowIfCancellationRequested();
            var game = games[i];
            var answer = EmulatedStart.Choose(data, system, installed, game.Start, game.Folder != null, game.Folder?.Id);
            // Its short file name is no title. One that is known already keeps what it has until the databases can be read again.
            if (!whole && before.Contains(game.Path) && arcade?.ContainsKey(Path.GetFileNameWithoutExtension(game.Path)) != true)
            {
                yield return new(Source, game.Path, "", Path.GetDirectoryName(game.Path)!, InstallState.Ready);
                continue;
            }
            // The folder of the game, not of the emulator: that one would make all its games look like the same one.
            yield return new(Source, game.Path, titles[i], game.Folder != null ? game.Path : Path.GetDirectoryName(game.Path)!, InstallState.Ready,
                answer.Launch, system.Name, Mark: $"{system.Name}|{Path.GetFileName(game.Path).ToLowerInvariant()}|{game.Size}");
        }
    }

    private static EmulatedTitle.Named Name(Found game, Dictionary<string, string>? arcade)
    {
        var file = Path.GetFileName(game.Path);
        if (game.Folder != null) return new(game.Folder.Title ?? EmulatedTitle.Clean(file), file, game.Subfolder, file);
        var name = Path.GetFileNameWithoutExtension(file);
        if (arcade != null && arcade.TryGetValue(name, out var title)) return new(EmulatedTitle.Clean(title, true), title, game.Subfolder, name);
        // "Crazy Taxi\disc.gdi": only the folder names the game.
        if (Nameless().IsMatch(name) && game.Subfolder.Length > 0) name = Path.GetFileName(game.Subfolder);
        return new(EmulatedTitle.Clean(name), name, game.Subfolder, file);
    }

    // The first database that knows a game names it. The others fill the gaps.
    // Whole: every database could be read, so a game without a title really has none.
    private static Dictionary<string, string>? ArcadeTitles(ConsoleInfo system, Found[] games, InstalledEmulator[] installed, out bool whole)
    {
        whole = system.Titles == null;
        if (system.Titles == null || installed.Select(e => e.DatabaseFolder).OfType<string>().FirstOrDefault() is not { } folder) return null;
        var wanted = games.Select(game => Path.GetFileNameWithoutExtension(game.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        whole = true;
        foreach (var file in system.Titles)
        {
            if (wanted.Count == 0) break;
            var more = ArcadeNames.Titles(Path.Combine(folder, file), wanted, out bool read);
            foreach (var (name, title) in more) titles[name] = title;
            whole &= read;
            wanted.ExceptWith(titles.Keys);
        }
        return titles;
    }

    [GeneratedRegex(@"^(disc|disk|cd|game|image|default|track|eboot|rom)[\s_-]*\d*$", RegexOptions.IgnoreCase)] private static partial Regex Nameless();
}
