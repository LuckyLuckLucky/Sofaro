namespace Sofaro.Core;

// What the player's earlier launcher knew. The reading side fills these values, the plan compares them with the library,
// and the store keeps what was taken over. Paths and titles are personal: they never go into a log.

// Files are the game files that start it, Folder is only set when it belongs to this game alone. Hidden and OwnTitle are true
// only for what the player did; what the launcher did by itself is left out by the reading side.
public sealed record PriorGame(string Id, string Title, string? SteamId, string? Folder, string[] Files, long Seconds,
    DateTimeOffset? LastPlayed, bool Hidden, bool OwnTitle, string[] Lists)
{
    public const string Pc = "PC", Recompilation = "Recompilation";

    // PC, Recompilation or the name of our console. Null when nobody can say, and then nothing is ever asked about this game.
    public string? Kind { get; init; }

    // Something of the player would be lost without it. Less than a minute was only a try.
    public bool Holds => Seconds >= 60 || Hidden || OwnTitle || Lists.Length > 0;

    // Records compare arrays by reference.
    public bool SameAs(PriorGame other) => this with { Files = other.Files, Lists = other.Lists } == other &&
        Files.SequenceEqual(other.Files) && Lists.SequenceEqual(other.Lists);

    // "-windowed" is a switch. "monkey", "440" or "--id=440" can be the game that a shared program starts, so that program
    // and its folder prove nothing.
    public static bool NamesAGame(string argument) => argument.Length > 0 && (argument[0] is not ('-' or '/') || argument.Contains('='));
}

// The defaults are Lumen's own. A value that equals them was never a choice of the player.
public sealed record PriorSettings(int TextSize = 1, bool ReducedMotion = false, int RepeatDelayMs = 400,
    string PadGlyphs = "xbox", bool SwapAB = false);

// Notes say in plain words what was left out and why.
public sealed record PriorData(PriorGame[] Games, PriorSettings Settings, string[] Notes)
{
    // The cover of an entry, as a path inside the pictures of the earlier launcher. It is only a name: whoever opens it checks it.
    public IReadOnlyDictionary<string, string> Covers { get; init; } = new Dictionary<string, string>();
    // The large picture behind a game, also a path below the pictures of Playnite.
    public IReadOnlyDictionary<string, string> Backgrounds { get; init; } = new Dictionary<string, string>();

    // What the earlier launcher says about an entry.
    public IReadOnlyDictionary<string, GameText> Texts { get; init; } = new Dictionary<string, GameText>();

    // False when these are only the entries that wait for their game. Then a missing entry says nothing.
    public bool Whole { get; init; } = true;
}

// The play time from before Sofaro, one row per game of the earlier launcher. It is no session.
// The row also says that title, visibility and lists of this game were taken over, so they are never offered twice.
public sealed record PriorPlay(string PriorId, string GameId, long Seconds, DateTimeOffset? LastPlayed);

public sealed record ListEntry(string List, string GameId);

// An entry of the earlier launcher and a game of the library. An answer of the player always belongs to both: after another
// search the same entry can be asked about another game.
public sealed record PriorPair(string PriorId, string GameId);

// Rows to add or to replace by their key: Play and Waiting by the id of the entry, Lists and Refused by both values.
public sealed record PriorRows(PriorPlay[] Play, ListEntry[] Lists)
{
    public static readonly PriorRows Empty = new([], []);

    // Entries whose game is not here. They stay until it comes, also when the earlier launcher is long gone.
    public PriorGame[] Waiting { get; init; } = [];
    public string[] WaitingGone { get; init; } = [];
    public PriorPair[] Refused { get; init; } = [];

    public bool IsEmpty => Play.Length + Lists.Length + Waiting.Length + WaitingGone.Length + Refused.Length == 0;

    // Whether an import has been here. Lists say nothing about it: the player fills them in Sofaro too.
    public bool Imported => Play.Length + Waiting.Length + Refused.Length > 0;

    // For looking again after new games were found.
    public PriorData Again => new(Waiting, new(), []) { Whole = false };

    // The hours per game of the library. A row without hours and date only says that the game was taken over.
    public Dictionary<string, PlayTime> PlayTimes(Func<string, string> resolve) =>
        Play.Where(row => row.Seconds > 0 || row.LastPlayed != null).GroupBy(row => resolve(row.GameId), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new PlayTime(group.Any(row => row.Seconds > 0) ? TimeSpan.FromSeconds(group.Sum(row => row.Seconds)) : null,
                group.Max(row => row.LastPlayed), null), StringComparer.Ordinal);

    // The rows after a change, without reading them again.
    public PriorRows With(PriorRows more)
    {
        var replaced = more.Play.Select(row => row.PriorId).ToHashSet(StringComparer.Ordinal);
        var moved = more.Waiting.Select(game => game.Id).Concat(more.WaitingGone).ToHashSet(StringComparer.Ordinal);
        return new([.. Play.Where(row => !replaced.Contains(row.PriorId)), .. more.Play], [.. Lists.Union(more.Lists)])
        {
            Waiting = [.. Waiting.Where(game => !moved.Contains(game.Id)), .. more.Waiting],
            Refused = [.. Refused.Union(more.Refused)]
        };
    }
}

// The file behind it. Apply writes both parts in one transaction and throws an IOException when nothing was saved,
// also when the library lives only in memory.
public interface IPriorFile
{
    PriorRows LoadPrior();
    void Apply(LibraryChange change, PriorRows rows);
}

public interface IPriorStore
{
    LibrarySnapshot Load();
    PriorRows LoadPrior();

    // Gives edit the newest state and saves its result: both parts or nothing, in one transaction. Nobody else may change the
    // library between the two, because the change holds whole rows and would undo what the player just did.
    // Throws when nothing was saved.
    void Change(Func<LibrarySnapshot, PriorRows, (LibraryChange Library, PriorRows Rows)> edit);
}
