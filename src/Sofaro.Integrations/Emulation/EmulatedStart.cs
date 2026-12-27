using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

// Launch is null when there is no program to start at all. Problem says in plain words why the game would not run now.
// Both together mean: the emulator is there, but it lacks something or cannot open the file.
// MayRun: the problem is only likely. BIOS files have many names, and a list of arcade games can be old.
public sealed record StartAnswer(FoundLaunch? Launch, string? Problem, bool MayRun = false);

// Chooses the emulator of a game and says what is missing. Pure: it only compares what InstalledEmulators found.
public static class EmulatedStart
{
    // The question before a start: null means go ahead. Console and key are those of the stored installation.
    // Look for the emulators again before asking, so a BIOS file that was just copied counts.
    public static StartProblem? Problem(EmulationData data, InstalledEmulator[] installed, string? console, string sourceKey) =>
        Now(data, installed, console, sourceKey).Problem;

    // The same with the start it speaks about. That one has to be used, because the last search can have found another one.
    public static (FoundLaunch? Launch, StartProblem? Problem) Now(EmulationData data, InstalledEmulator[] installed, string? console, string sourceKey)
    {
        if (data.System(console) is not { } system) return default;
        if (!File.Exists(sourceKey) && !Directory.Exists(sourceKey)) return (null, StartProblem.NotFound);
        FolderGame? folder = null;
        // What the emulator opens lies inside the folder. The search looks for it the same way.
        if (system.GameFolder != null)
            try
            {
                folder = FolderGame.Of(sourceKey, system.GameFolder);
                if (folder == null && Directory.Exists(sourceKey)) return (null, StartProblem.NotFound);
            }
            // It says nothing about the game, so the player may try, with what the last search found.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (null, new("The folder of the game could not be read.", MayRun: true)); }
        var answer = Choose(data, system, installed, folder?.File ?? sourceKey, folder != null, folder?.Id);
        if (answer.Problem is { } problem) return (answer.Launch, new(problem, answer.MayRun));
        // The emulator would ask that computer for it. A player with games on a server knows it, everybody else learns it here.
        try { return (answer.Launch, folder == null && GameParts.LeadsAway(sourceKey) ? new(Say.It("Its list of discs or tracks names a file on another computer. Start it only when you know that one."), MayRun: true) : null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (answer.Launch, null); }
    }

    // Known without a look at the disk, which can sleep: Sofaro knows no emulator for this console, whatever lies on the PC. For home, where nothing is asked.
    public static StartProblem? Never(EmulationData data, string? console) => data.System(console) is { Start.Length: 0 } system ? new($"Sofaro knows no emulator for {system.Name} yet.") : null;

    // Where the game itself lies: its folder or file, or what was unpacked out of its archive.
    public static string PlaceOf(EmulationData data, string? console, string sourceKey)
    {
        try { return (data.System(console)?.GameFolder is { } inside ? FolderGame.Place(sourceKey, inside) : null) ?? UnpackedGames.File(sourceKey); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return sourceKey; }
    }

    // The title id that a game which is a folder names itself. The emulator names its saves after it.
    public static string? TitleId(EmulationData data, string? console, string sourceKey)
    {
        try { return data.System(console)?.GameFolder is { } inside ? FolderGame.Of(sourceKey, inside)?.Id : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // Game is the file the emulator opens. A game that is a folder can have a title id.
    internal static StartAnswer Choose(EmulationData data, ConsoleInfo system, InstalledEmulator[] installed, string game, bool isFolder, string? id)
    {
        if (!isFolder) game = GameParts.Opens(UnpackedGames.File(game), system);
        if (system.Start.Length == 0) return new(null, $"Sofaro knows no emulator for {system.Name} yet.");
        (int Close, StartAnswer Answer)? best = null;
        foreach (var start in system.Start)
        {
            var emulator = installed.FirstOrDefault(e => e.Info.Name == start.Emulator);
            var (close, problem) = Check(data, system, start, emulator, game, isFolder, id);
            var answer = new StartAnswer(emulator == null ? null : Launch(start, emulator, game, id), problem, problem != null && close is Unlisted or Lacking);
            if (problem == null) return answer;
            // The way that lacks the least is the one worth explaining.
            if (best == null || close > best.Value.Close) best = (close, answer);
        }
        return best!.Value.Answer;
    }

    private const int Unlisted = 1, Lacking = 4;

    private static (int Close, string? Problem) Check(EmulationData data, ConsoleInfo system, StartOption start, InstalledEmulator? emulator, string game, bool isFolder, string? id)
    {
        if (emulator == null) return (0, $"{start.Emulator} is not installed. It starts the games for {system.Name}.");
        var extension = isFolder ? "" : EmulationData.Extension(game);
        if (start.Database != null && emulator.Known.TryGetValue(start.Database, out var known) && !known.Contains(Path.GetFileNameWithoutExtension(game)))
            return (Unlisted, $"The arcade cores of {start.Emulator} do not know \"{Path.GetFileName(game)}\".");
        if (start.Core != null && !emulator.Cores.Contains(CoreFile(start)))
            return (2, $"{start.Emulator} has no core for {system.Name}. Download the core \"{start.Core}\" in {start.Emulator}.");
        if (!isFolder && data.IsArchive(game) && !(start.Archives ?? emulator.Info.Archives ?? []).Contains(extension))
            return (3, $"{start.Emulator} cannot open .{extension} files. Unpack the game first.");
        // Such an emulator starts folders only from its own store, where they are named after the id.
        if (isFolder && emulator.Info.InstalledArguments != null && (id == null || !emulator.InstalledIds.Contains(id))) return (3, $"The game must first be installed in {start.Emulator}.");
        var missing = (start.Needs ?? []).Where(need => emulator.Missing.Contains(need.Name) && need.Only?.Contains(extension) != false).ToArray();
        if (missing.Length == 0) return (Lacking, null);
        // Files that a setting names or the emulator installs itself have no folder to copy them to.
        bool copied = start.Core != null || missing.All(need => need.Bytes != null);
        return (Lacking, $"{start.Emulator} needs {string.Join(" and ", missing.Select(need => need.Name))}." + (copied ? $" The folder for it is {emulator.BiosFolder}." : ""));
    }

    private static FoundLaunch Launch(StartOption start, InstalledEmulator emulator, string game, string? id)
    {
        var arguments = UsesId(emulator, id) ? emulator.Info.InstalledArguments! : emulator.Info.Arguments;
        var core = start.Core == null ? "" : Path.Combine(emulator.CoreFolder ?? "", CoreFile(start));
        // The process name, because the folder of the installation is the one of the game, not of the emulator.
        return new(emulator.Program, [.. arguments.Select(part => part switch
        {
            "{core}" => core,
            "{id}" => id!,
            _ => part.Replace("{game}", game)
        })], Path.GetFileName(emulator.Program));
    }

    private static bool UsesId(InstalledEmulator emulator, string? id) => id != null && emulator.Info.InstalledArguments != null;

    // PlayStation folders are named after their title id, sometimes with more behind it.
    internal static string? IdOf(string path) =>
        Path.GetFileName(path) is { Length: >= 9 } name && name[..4].All(char.IsAsciiLetterUpper) && name[4..9].All(char.IsAsciiDigit) ? name[..9] : null;

    internal static string CoreFile(StartOption start) => start.Core + (OperatingSystem.IsWindows() ? "_libretro.dll" : "_libretro.so");
}
