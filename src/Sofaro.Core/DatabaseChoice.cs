namespace Sofaro.Core;

public static class DatabaseSources
{
    // Written to the database. Never rename one.
    public const string Igdb = "igdb", Steam = "steam";
}

// What the player said about a game in a database of games. It is above every rule of Sofaro. One per game and database.
// Entry is the number of the game there, null means "none of these". Title is its name there. Asked is the title the game had when
// the player answered, and Refused holds the numbers that were shown and not taken. "None of these" holds only for its console.
public sealed record DatabaseChoice(string GameId, string Source, string? Entry, string? Title, string Asked, string[] Refused, DateOnly Day)
{
    // The console whose games were shown. Null: not known, or the database has only one list.
    public string? Console { get; init; }

    public ChoiceKey Key => new(GameId, Source);
    public bool IsNone => Entry == null;
}

public readonly record struct ChoiceKey(string GameId, string Source);
