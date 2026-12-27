namespace Sofaro.Core;

// KeepWaiting and Stop are the two choices of a slow start. The name says which one is selected.
public enum DetailsButtons { None, Play, Continue, Resume, KeepWaiting, Stop }

// The button beside "Play". Loading is shown only when it takes long.
public enum TrailerButton { None, There, Chosen, Loading }

// Everything the details screen shows, as plain values. Equal content needs no new drawing.
public sealed record GameDetails(string Back, string Title, string Line, DetailsButtons Buttons,
    string? LastSession, string? Console, string? Genre, string? Note = null, string? LastBackup = null, string? Achievements = null, GameText? Text = null, string? Length = null)
{
    // The text is a question of Sofaro. A opens the answer instead of the reader.
    public bool Asks { get; init; }

    // It probably has a newer version, see UpdateRule.
    public string? Update { get; init; }

    // A opens the list behind this row.
    public const string AchievementsRow = "Achievements";

    // Message is what the launch has to say, or a warning. Without one the play time is shown.
    public static GameDetails Of(Game game, string back, PlayTime? played, LaunchState state, string? message,
        bool stop, StartProblem? problem, DateTimeOffset now, TimeZoneInfo zone, bool warned = false, string? backup = null, string? achievements = null, GameText? text = null, string? length = null)
    {
        bool browsing = state == LaunchState.Browsing;
        // The reason can be long, so it has its own place. The line says what the button does now.
        var shown = browsing ? problem : null;
        var line = (shown == null ? null : Short(shown, warned)) ?? message ?? PlayTexts.Facts(played, now, zone);
        var buttons = state switch
        {
            LaunchState.Browsing => played == null ? DetailsButtons.Play : DetailsButtons.Continue,
            LaunchState.StartSlow => stop ? DetailsButtons.Stop : DetailsButtons.KeepWaiting,
            // Seen only when the player switched to Sofaro during the game.
            LaunchState.Running or LaunchState.Recovered => DetailsButtons.Resume,
            _ => DetailsButtons.None
        };
        return new(back, game.Title ?? game.Id, line, buttons, PlayTexts.LastSession(played, now, zone), game.Original == null ? game.Console : Say.It($"Recompiled from {game.Original}"), game.Genre, shown == StartProblem.NotFound ? null : shown?.Text, backup, achievements, text, length);
    }

    // One line about it, where there is no room for the reason.
    public static string Short(StartProblem problem, bool warned = false) => problem == StartProblem.NotFound ? problem.Text
        : !problem.MayRun ? "It cannot start yet" : warned ? "Press again to start it anyway" : "Something is missing";

    public (string Label, string Value)[] Rows =>
        new (string Label, string? Value)[] { ("Last session", LastSession), ("Last backup", LastBackup), (AchievementsRow, Achievements), (Say.It("Update"), Update), ("Play length", Length) }
            .Where(row => !string.IsNullOrWhiteSpace(row.Value)).Select(row => (row.Label, row.Value!)).ToArray();
}
