using Sofaro.Core;
using Sofaro.Integrations.Local;
using Sofaro.Integrations.Steam;

namespace Sofaro.Integrations.Stores;

// What the installer of GOG writes into the registry of Windows about one game. DependsOn names the game an extra belongs to.
public sealed record GogEntry(string Id, string? Name, string? Folder, string? Program = null, string? Arguments = null, string? DependsOn = null);

// The installed games of GOG. They are started directly, so GOG's own program is not needed. Entries stay behind when a folder is just
// deleted, so only the folder proves a game. What counts as a game follows Playnite's GOG plugin (MIT); the code is our own.
// Entries is null when Windows did not let us read them.
public sealed class GogGames(Func<GogEntry[]?> entries, Func<string, string> real) : IGameSource
{
    private static readonly TimeSpan Writing = TimeSpan.FromMinutes(10);
    public string Name => LibrarySources.Gog;

    public SourceResult Read(CancellationToken stop)
    {
        var games = new Dictionary<string, FoundGame>(StringComparer.Ordinal);
        List<string> problems = [];
        if (entries() is not { } all) return new(LibrarySources.Gog, false, [], "GOG's list of games could not be read.");
        foreach (var entry in all)
        {
            if (stop.IsCancellationRequested) return Result(false);
            try
            {
                if (Game(entry) is { } game) games.TryAdd(entry.Id, game);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problems.Add($"{entry.Name ?? entry.Id} could not be read."); }
        }
        return Result(problems.Count == 0);

        SourceResult Result(bool complete) => new(LibrarySources.Gog, complete, [.. games.Values], problems.Count == 0 ? null : string.Join(" ", problems));
    }

    private FoundGame? Game(GogEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.DependsOn) || entry.Folder is not { Length: > 0 } folder || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(folder)) return null;
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (Path.GetPathRoot(folder) is not { Length: > 0 } drive || drive.Length >= folder.Length) return null;
        if (!Directory.Exists(folder)) return Directory.Exists(drive) ? null : new(LibrarySources.Gog, entry.Id, "", "", InstallState.Offline);
        folder = real(folder);
        var file = Path.Combine(folder, $"goggame-{entry.Id}.info");
        bool held = false;
        var info = File.Exists(file) ? GogInfo.Read(folder, file, out held) : null;
        // Nobody can say now whether it is a game or an extra, and the registry does not tell. It is looked at again.
        if (held) throw new IOException("held");
        // The folder belongs to another game, so this is one of its extras.
        if (info == null && IsOfAnother(folder, entry.Id)) return null;
        // Without a way to start it is music or a book, or an extra that lies in the folder of its game.
        if (info is { Extra: true }) return null;
        var launch = info?.Program is { } program ? new FoundLaunch(program, info.Arguments)
            : Own(folder, entry.Program) is { } named ? new FoundLaunch(named, GameProgram.Arguments(entry.Arguments ?? "")) : null;
        if (launch == null)
        {
            // Being updated: the game is there, only nobody can say right now how it starts. One that stays broken for good says nothing about the
            // others, or no game of GOG could ever be missing again.
            bool broken = File.Exists(file) && info == null;
            if (broken && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < Writing) throw new IOException("broken");
            if (!broken && info is not { Starts: true }) return null;
        }
        return new(LibrarySources.Gog, entry.Id, SteamGames.Clean(entry.Name) ?? SteamGames.Clean(info?.Name) ?? Path.GetFileName(folder), folder, launch == null ? InstallState.Partial : InstallState.Ready, launch, "PC");
    }

    private static bool IsOfAnother(string folder, string id)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "goggame-*.info"))
        {
            var info = GogInfo.Read(folder, file, out bool held);
            // Nobody can say now whose folder it is, and an extra must not stand there as a game.
            if (held) throw new IOException("held");
            if (info is { Id: { } game, Extra: false, Starts: true } && game != id) return true;
        }
        return false;
    }

    // The registry holds a full path, some old installers only the name.
    private string? Own(string folder, string? program)
    {
        if (string.IsNullOrWhiteSpace(program)) return null;
        program = program.Trim().Trim('"');
        if (program.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        // The registry can know the way through a link, and the folder here is the true one.
        return GameProgram.Inside(folder, Path.IsPathFullyQualified(program) ? Path.GetRelativePath(folder, Path.Combine(real(Path.GetDirectoryName(program)!), Path.GetFileName(program))) : program);
    }
}
