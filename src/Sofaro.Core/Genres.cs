namespace Sofaro.Core;

// The kinds of games as the player sees them. Texts bring up to three in one line, and the sources spell the same one differently.
public static class Genres
{
    private static readonly Dictionary<string, string> Spelled = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Role-playing (RPG)"] = "Role-playing", ["RPG"] = "Role-playing", ["Simulator"] = "Simulation", ["Sports"] = "Sport",
        ["Turn-based strategy (TBS)"] = "Turn-based strategy", ["Real Time Strategy (RTS)"] = "Real-time strategy",
        ["Hack and slash/Beat 'em up"] = "Beat 'em up", ["Quiz/Trivia"] = "Quiz", ["Card & Board Game"] = "Cards and board games",
        // What a game costs or who made it is no kind of game.
        ["Free To Play"] = "", ["Early Access"] = "", ["Indie"] = ""
    };

    public static string[] Of(string? genre) => string.IsNullOrWhiteSpace(genre) ? [] :
        [.. genre.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(one => Spelled.GetValueOrDefault(one, one)).Where(one => one != "").Distinct(StringComparer.OrdinalIgnoreCase)];
}
