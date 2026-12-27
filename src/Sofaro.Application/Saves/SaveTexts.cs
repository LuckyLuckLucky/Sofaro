using System.Globalization;
using Sofaro.Core;

namespace Sofaro.Application.Saves;

// Sentences for the player. No word like archive or journal, and "safe" only when it is certain.
public static class SaveTexts
{
    // The row "Last backup" of the details. Null: this game never had one, so there is nothing to say.
    public static string? Last(SaveStatus? status, bool waiting, DateTimeOffset now, TimeZoneInfo zone, bool emulated = true)
    {
        if (waiting) return "Will be backed up soon";
        if (status == null) return null;
        var good = status.Good is { } at ? When(at, now, zone) : null;
        return status.Outcome switch
        {
            BackupOutcome.Stored or BackupOutcome.Unchanged => good == null ? "Not complete"
                : $"Safe, {good}{(status.Problems is [var first, ..] ? ", but " + But(first) : "")}{Lost()}",
            BackupOutcome.Incomplete => With(status.Problems.Length == 1 ? "Not complete, 1 thing is missing" : $"Not complete, {status.Problems.Length} things are missing") + Lost(),
            BackupOutcome.NoSaves => With(emulated ? "No saves found" : "Sofaro does not know where this game keeps its saves"),
            BackupOutcome.RestoreOpen => With("Waits for the restore"),
            BackupOutcome.Failed => With("Not backed up"),
            _ => "Will be backed up soon"
        };

        string Lost() => status.Losses is [var loss, ..] ? $". {What(loss)}, the backup of {When(loss.Kept, now, zone)} has {(loss.Files == 1 ? "it" : "them")}" : "";
        string With(string text) => good == null ? text : $"{text}. Last good one: {good}";
    }

    // Beside "Back up now" in the menu over a game.
    public const string Copying = "Being copied…";
    public static string Copied(BackupResult? result) => result switch
    {
        { Outcome: BackupOutcome.Stored, LowSpace: true } => "Copied. The drive for backups is almost full",
        { Outcome: BackupOutcome.Stored } => "Copied. It stands under Saves in the options of the game",
        { Outcome: BackupOutcome.Unchanged } => "Nothing new: the last copy has the same save",
        { Outcome: BackupOutcome.Incomplete } => result.Problems.Any(p => p.Kind is SaveTrouble.Locked or SaveTrouble.Changing) ? "Copied in part, the game is writing. Try it again in a moment"
            : "Copied, but something is missing. It stands under Saves in the options of the game",
        { Outcome: BackupOutcome.NoSaves } => "No save of this game was found",
        { Outcome: BackupOutcome.RestoreOpen } => "Not now: a restore was cut off. See Saves in the options of the game",
        { LowSpace: true } => "Not copied, the drive for backups is full",
        { Outcome: BackupOutcome.Failed, Problems: [{ Kind: SaveTrouble.Locked or SaveTrouble.Changing }, ..] } => "Not copied, the save is in use. Try it again in a moment",
        { Outcome: BackupOutcome.Failed } => "Not copied, the save or the folder with the backups cannot be reached",
        _ => "Not copied. Try it again in a moment"
    };

    internal static string Part(string? part) => part switch { SaveParts.Mods => "the mods", SaveParts.Rest => "the files of no known game", _ => "the rest" };

    // The save itself is stored, but not everything beside it.
    private static string But(SaveProblem problem) => problem.Kind switch
    {
        SaveTrouble.NoRoom => $"there was no room for {Part(problem.Part)}",
        SaveTrouble.TooLarge => $"{Part(problem.Part)} are too large",
        SaveTrouble.Locked or SaveTrouble.Changing => $"some of {Part(problem.Part)} were in use",
        _ => $"some of {Part(problem.Part)} could not be stored"
    };

    private static string What(SaveLoss loss) => (loss.Smaller, loss.Files) switch
    {
        (false, 1) => "1 file is gone", (false, var n) => $"{n} files are gone", (true, 1) => "1 file is much smaller", (true, var n) => $"{n} files are much smaller"
    };

    // For the line at the bottom, right after the game. The player may want an older save back, and it is still there.
    internal static string Loss(string title, SaveLoss loss, DateTimeOffset now, TimeZoneInfo zone) =>
        $"The save of {title}: {Path.GetFileName(loss.Path)} is {(loss.Smaller ? "much smaller than before" : "gone")}{(loss.Files > 1 ? $", and {loss.Files - 1} more" : "")}. The backup of {When(loss.Kept, now, zone)} has it.";

    internal static string When(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var (day, today) = (TimeZoneInfo.ConvertTime(at, zone), TimeZoneInfo.ConvertTime(now, zone).Date);
        var time = DayTime.Text(day.DateTime);
        return day.Date == today ? $"today {time}" : day.Date == today.AddDays(-1) ? $"yesterday {time}" : day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }
}
