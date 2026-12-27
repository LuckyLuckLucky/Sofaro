namespace Sofaro.Core;

// A restore that was cut off, for example by a power cut. Program is the emulator the game is played with, null for a game
// with its own program. Unsure: the game could not be looked up, so nobody knows its program right now.
public sealed record CutRestore(string GameId, string Title, string? Program, bool Unsure = false);

// What stands between a game and its start. Ask: nobody can say whether a restore was cut off, the player decides.
public enum SaveGate { Free, Restoring, CutOff, CutOffElsewhere, Ask }

// Decides between playing and restoring, so a game never writes into a save that is just being put back, and a half-restored
// one is never played. Every start and every restore asks here first. One wins, whichever thread asks.
public sealed class SaveLock
{
    private readonly Lock gate = new();
    private CutRestore[]? open = [];
    private string? restoring;
    private bool playing;

    // The title of the game whose save is being put back right now.
    public string? Restoring
    {
        get { lock (gate) return restoring; }
    }

    // A restore of a known game was cut off.
    public bool HasCuts
    {
        get { lock (gate) return open?.Any(cut => cut.GameId != "") == true; }
    }

    // Null when the folder with the backups cannot be read, so nobody knows.
    public void Known(CutRestore[]? cut)
    {
        lock (gate) open = cut;
    }

    // Program as in CutRestore. Confirmed: the player said yes to Ask. Free means that the game counts as playing until Ended.
    // Now gives the id that an older one leads to: the game can have been joined into this one after its restore was cut off.
    public (SaveGate Gate, string? Text) Start(string gameId, string? program, bool confirmed = false, Func<string, string>? now = null) =>
        Start(gameId, program, _ => confirmed, now);

    // The same with a yes for each question: Yes gets its text. What is asked can change between two presses, and then the yes was to another one.
    public (SaveGate Gate, string? Text) Start(string gameId, string? program, Func<string, bool> yes, Func<string, string>? now = null)
    {
        (SaveGate, string?)? Asks(string text) => yes(text) ? null : (SaveGate.Ask, text);
        lock (gate)
        {
            if (restoring != null) return (SaveGate.Restoring, "Your save is being restored. The game can start right after it.");
            if (open == null)
            {
                if (Asks("Sofaro cannot check whether your save is complete, because the folder with the backups is not there.") is { } away) return away;
            }
            else if (open.Any(cut => (now?.Invoke(cut.GameId) ?? cut.GameId) == gameId))
                return (SaveGate.CutOff, "Restoring the save of this game was cut off. Finish it or take it back first.");
            // The saves of two games can lie in one folder of their emulator.
            else if (program != null && open.FirstOrDefault(cut => Same(cut.Program, program)) is { } other)
                return (SaveGate.CutOffElsewhere, $"Restoring the save of {other.Title} was cut off, and both games use the same emulator. Finish it or take it back first.");
            // Its note is damaged, so it can have been the save of this game.
            else if (open.Any(cut => cut.GameId == "") && Asks("Restoring a save was cut off, and nobody can say of which game. The save of this one may be incomplete.") is { } damaged)
                return damaged;
            else if (open.FirstOrDefault(cut => cut.Unsure) is { } one &&
                Asks($"Restoring the save of {one.Title} was cut off, and Sofaro cannot check right now whether this game uses the same save.") is { } unsure)
                return unsure;
            playing = true;
            return (SaveGate.Free, null);
        }
    }

    // A game that was found running, or started outside of Sofaro. It cannot be stopped any more, only a restore can.
    public void Playing()
    {
        lock (gate) playing = true;
    }

    // The game has ended, or its start failed.
    public void Ended()
    {
        lock (gate) playing = false;
    }

    // False while a game is played or another save is being put back. True holds the lock until Restored.
    public bool Restore(string title)
    {
        lock (gate)
        {
            if (playing || restoring != null) return false;
            restoring = title;
            return true;
        }
    }

    public void Restored()
    {
        lock (gate) restoring = null;
    }

    private static bool Same(string? a, string b) => a != null && string.Equals(a.Replace('/', '\\'), b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
}
