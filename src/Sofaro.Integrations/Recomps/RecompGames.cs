using System.Text.Json;
using System.Text.RegularExpressions;
using Sofaro.Core;
using Sofaro.Integrations.Local;

namespace Sofaro.Integrations.Recomps;

// A port the library already has. Program is what an import found for it, null while it was not set up.
public sealed record KnownRecomp(string Key, string Folder, string? Program);

// One project. Reason says in plain words why it cannot start, null when it can. An empty title means that no list
// names it any more and only its state is known.
public sealed record RecompPort(string Key, string Title, string Console, string Folder, InstallState State,
    string? Launcher = null, FoundLaunch? Launch = null, string? Reason = null);

// Recompilations: console games as programs of their own, from the lists of the launchers that install them.
// The launchers are never started and their files never changed. real gives the true path of a folder behind links,
// the same one LocalGames uses, so the merge can join both by folder.
public sealed partial class RecompGames(Func<RecompPlace[]> places, Func<KnownRecomp[]> known, Func<string, string> real) : IGameSource
{
    public const string Source = LibrarySources.Recomp;

    private sealed record Copy(ListedPort Listed, string Folder, InstallState State, FoundLaunch? Launch, string? Reason);

    // The known ports of a library, for the constructor.
    public static KnownRecomp[] Known(LibrarySnapshot library)
    {
        var programs = library.Launches.Where(l => l.Origin == LaunchOrigin.Import).ToDictionary(l => l.InstallationId, l => l.Launch.Program);
        return [.. library.Installations.Where(i => i.Source == Source)
            .Select(i => new KnownRecomp(i.SourceKey, i.Folder, programs.GetValueOrDefault(i.Id)))];
    }

    // Never complete: a list can vanish with its launcher while the games stay. Only the folder of a game decides,
    // so a port that is gone is named here as missing instead of being left out.
    public SourceResult Read(CancellationToken stop)
    {
        var ports = Ports(out var problem, stop);
        return new(Source, false, [.. ports.Select(p =>
            new FoundGame(Source, p.Key, p.Title, p.Folder, p.State, p.Launch, p.Title.Length == 0 ? null : p.Console))], problem, Facts: true);
    }

    // The same with the reasons, for the page of a game.
    public RecompPort[] Ports(out string? problem, CancellationToken stop)
    {
        List<string> problems = [];
        List<RecompPort> ports = [];
        try
        {
            var before = known();
            ports = [.. Named(Projects(problems, stop), before)];
            var keys = ports.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            ports.AddRange(before.Where(k => !keys.Contains(k.Key)).Select(Unlisted));
        }
        // What was found so far is not worth keeping: the best copy of a project may be in the list that was not read.
        catch (OperationCanceledException) { ports = []; }
        problem = problems.Count == 0 ? null : string.Join(" ", problems);
        return [.. ports];
    }

    // All copies of the same project together: same repository or same folder.
    private List<List<Copy>> Projects(List<string> problems, CancellationToken stop)
    {
        List<List<Copy>> projects = [];
        foreach (var place in places().OrderBy(p => p.Launcher))
        {
            stop.ThrowIfCancellationRequested();
            ListedPort[] listed;
            var launcher = RecompLists.Name(place.Launcher);
            // No list means that this launcher is not used here. That is nothing to report.
            if (!File.Exists(Path.Combine(place.Folder, RecompLists.File(place.Launcher)))) continue;
            try { listed = RecompLists.Read(place); }
            catch (JsonException) { problems.Add($"The list of {launcher} is damaged."); continue; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problems.Add($"The list of {launcher} could not be read."); continue; }
            foreach (var port in listed)
            {
                stop.ThrowIfCancellationRequested();
                try { Add(Check(port, stop)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problems.Add($"{port.Folder} could not be read."); }
            }
        }
        return projects;

        void Add(Copy copy)
        {
            // One new copy can prove that two projects are the same: its repository is that of one, its folder that of the other.
            var same = projects.Where(project => project.Any(c => Same(c, copy))).ToArray();
            if (same.Length == 0) { projects.Add([copy]); return; }
            foreach (var other in same[1..])
            {
                same[0].AddRange(other);
                projects.Remove(other);
            }
            same[0].Add(copy);
        }

        static bool Same(Copy a, Copy b) => a.Listed.Repository != null && a.Listed.Repository == b.Listed.Repository || IsSame(a.Folder, b.Folder);
    }

    private static IEnumerable<RecompPort> Named(List<List<Copy>> projects, KnownRecomp[] known)
    {
        // The copy that can start wins, then the order of the launchers.
        var chosen = projects.Select(copies => (Copies: copies, Best: copies.MinBy(c => Rank(c.State))!, Key: Key(copies), Title: Title(copies))).ToArray();
        var keys = chosen.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        // Two ports of one game that are both there are told apart by the name of the project.
        var twice = chosen.Where(p => p.Best.State != InstallState.Missing).GroupBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (copies, best, own, title) in chosen)
        {
            // A project can get another repository, or lose the list that named it. In the same folder it stays the same game.
            var key = known.Any(k => k.Key == own) ? own
                : known.FirstOrDefault(k => !keys.Contains(k.Key) && copies.Any(c => IsSame(c.Folder, k.Folder)))?.Key ?? own;
            // The installed copy can be one whose list is gone. A copy that was never installed does not make it missing.
            if (known.FirstOrDefault(k => k.Key == key) is { } stored && !copies.Any(c => IsSame(c.Folder, stored.Folder)) &&
                Unlisted(stored) is var still && Rank(still.State) < Rank(best.State))
            {
                yield return still;
                continue;
            }
            var project = copies.Select(c => RecompProjects.Find(c.Listed.Repository)).FirstOrDefault(p => p != null);
            yield return new(key, twice.Contains(title) ? copies.Select(c => c.Listed.Name).FirstOrDefault(n => n != null) ?? title : title,
                project?.Console ?? copies.Select(c => c.Listed.Console).FirstOrDefault(c => c != null) ?? GameFolders.Recompilation,
                best.Folder, best.State, best.Listed.Launcher, best.Launch, best.Reason);
        }
    }

    // Missing is the usual state of what a launcher only offers, so a copy on a drive that is away says more.
    private static int Rank(InstallState state) => state switch { InstallState.Ready => 0, InstallState.Offline => 1, InstallState.Partial => 2, _ => 3 };

    private static string Key(List<Copy> copies) =>
        copies.Select(c => c.Listed.Repository).FirstOrDefault(r => r != null) ?? copies[0].Folder.ToLowerInvariant();

    // The name of the game reads better than that of the project: "The Legend of Zelda", not "Ship of Harkinian".
    private static string Title(List<Copy> copies) =>
        copies.Select(c => RecompProjects.Find(c.Listed.Repository)?.Title).FirstOrDefault(t => t != null) ??
        copies.Select(c => c.Listed.Game).FirstOrDefault(t => t != null) ??
        copies.Select(c => c.Listed.Name).FirstOrDefault(t => t != null) ?? Path.GetFileName(copies[0].Folder);

    // In the library, but in no list that could be read.
    private static RecompPort Unlisted(KnownRecomp port)
    {
        var (state, reason) = !HasDrive(port.Folder) ? Away(port.Folder)
            : port.Program != null && File.Exists(port.Program) ? (InstallState.Ready, null)
            : port.Program == null && Directory.Exists(port.Folder) ? (InstallState.Partial, "It was not set up yet.")
            : Gone(port.Folder);
        return new(port.Key, "", "", port.Folder, state, Reason: reason);
    }

    // Is the real program there? "Installed" in a list proves nothing.
    private Copy Check(ListedPort port, CancellationToken stop)
    {
        bool there = Directory.Exists(port.Folder);
        var folder = there ? real(port.Folder) : port.Folder;
        if (there && OfPort(folder) is { } own) return Ready(folder, own.Program, own.Arguments);
        if (port.Program is { } name && !IsSetup(name))
        {
            if (there && Inside(folder, name) is { } inside) return Ready(folder, inside, []);
            // A setup program can put the game elsewhere, and the launcher then names it with its whole path.
            if (IsProgram(name) && Path.IsPathFullyQualified(name) && File.Exists(name))
            {
                // A running game is recognised by its folder, so it must be the one the program lies in.
                // Never one that holds more than this game.
                var at = real(Path.GetDirectoryName(Path.GetFullPath(name))!);
                bool shared = Path.GetPathRoot(at) == at || IsInside(at, folder);
                return Ready(shared || IsInside(folder, at) ? folder : at, Path.GetFullPath(name), []);
            }
        }
        if (!HasDrive(port.Folder)) return Not(Away(port.Folder));
        if (!there) return Not(Gone(port.Folder));
        bool setup = Directory.EnumerateFiles(folder, "*.exe").Any(IsSetup);
        // Beside a setup program only the top counts: deeper lie its tools, and they look like programs too.
        if (GameProgram.Choose(folder, stop) is { } guess && !IsSetup(guess.Path) && (!setup || IsSame(Path.GetDirectoryName(guess.Path)!, folder)))
            return Ready(folder, guess.Path, guess.Arguments);
        return Not(setup ? (InstallState.Partial, $"Only its setup program is there. Set it up in {port.Launcher} first.")
            : (InstallState.Missing, $"No program was found in {port.Folder}."));

        Copy Ready(string at, string program, string[] arguments) =>
            new(port, at, InstallState.Ready, new(program, [.. arguments, .. port.Arguments]), null);
        Copy Not((InstallState State, string? Reason) why) => new(port, folder, why.State, null, why.Reason);
    }

    private static (string Program, string[] Arguments)? OfPort(string folder) =>
        RecompLists.OfPort(folder) is { } start && start.Programs.Where(name => !IsSetup(name)).Select(name => Inside(folder, name)).FirstOrDefault(p => p != null)
            is { } program ? (program, start.Arguments) : null;

    // An existing program inside the folder.
    private static string? Inside(string folder, string name)
    {
        if (!IsProgram(name) || Path.IsPathRooted(name)) return null;
        var path = Path.GetFullPath(Path.Combine(folder, name));
        return IsInside(folder, path) && File.Exists(path) && !GameProgram.ByLink(folder, path) ? path : null;
    }

    private static bool IsInside(string folder, string path) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool IsProgram(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    private static bool IsSetup(string file) => Setup().IsMatch(Path.GetFileNameWithoutExtension(file));
    private static bool IsSame(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
    private static bool HasDrive(string folder) => Directory.Exists(Path.GetPathRoot(folder));
    private static (InstallState, string?) Away(string folder) => (InstallState.Offline, $"The drive {Path.GetPathRoot(folder)} is not connected.");
    private static (InstallState, string?) Gone(string folder) => (InstallState.Missing, $"It is not installed in {folder}.");

    [GeneratedRegex("setup|install|^unins", RegexOptions.IgnoreCase)]
    private static partial Regex Setup();
}
