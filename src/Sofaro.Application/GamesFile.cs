using Sofaro.Core;

namespace Sofaro.Application;

// games.json of an older Sofaro. It is only read, and only until it was taken over once: Complete says that all of it is here.
// Its games are entries of the player, so the merge never marks one of them as missing.
public sealed class GamesFile(string folder) : IGameSource
{
    public string Name => LibrarySources.File;

    public SourceResult Read(CancellationToken stop)
    {
        if (!File.Exists(Path.Combine(folder, "games.json"))) return new(LibrarySources.File, false, []);
        try
        {
            return new(LibrarySources.File, true, [.. GameList.Read(folder).Select(game => new FoundGame(LibrarySources.File, game.Id,
                game.Title ?? game.Id, game.InstallFolder, InstallState.Ready,
                new(game.Executable, game.Arguments, game.ProcessName, game.Exclude, game.ViaLauncher), game.Console, game.Genre))]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(LibrarySources.File, false, [], error.Message);
        }
    }
}
