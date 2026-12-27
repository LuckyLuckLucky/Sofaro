using System.Text.Json.Serialization;
using Sofaro.Core;

namespace Sofaro.Application.Saves;

// A backup belongs to the id of a game, never to its title or file name. OldIds are games joined into this one.
// Content is the game file or folder an emulator opens. Helpers may keep running after the game.
// Core is the core of RetroArch, as its file name without the ending. Twins are the titles of other games with the same core
// and the same file name: RetroArch writes one save for all of them. ConsoleId is the title id that the game itself names.
public sealed record SaveGame(string Id, string Title, string Program, string Folder, string? Content = null,
    string? ProcessName = null, string[]? Helpers = null, string[]? OldIds = null, string? AppId = null,
    string? Core = null, string[]? Twins = null, string? ConsoleId = null)
{
    public string[] Ids => [Id, .. OldIds ?? []];

    // How its program and its folder were called at earlier backups. The save can still lie under one of these names. Sofaro remembers them
    // itself: a backup is a file that anybody can have made, so it names no folder of the user.
    internal string[]? OldNames { get; init; }
    // Both notes with these names are damaged or gone, so a folder of an earlier name can be missing without anybody noticing.
    internal bool NamesLost { get; init; }

    // The other games of the library that no emulator plays. One of them can save in the same folder, also when it was never played here.
    internal Neighbour[]? Others { get; init; }
    internal sealed record Neighbour(string Program, string Folder, string? ProcessName);

    // The library in which this game is listed, also when it is hidden or was uninstalled right after playing: its save usually
    // lies somewhere else and is still there. A missing place counts only when the game has no other.
    public static LibrarySnapshot Known(LibrarySnapshot library, string id)
    {
        var resolve = library.Resolver();
        bool gone = !library.Installations.Any(i => i.State is InstallState.Ready or InstallState.Offline && resolve(i.GameId) == id);
        return library with
        {
            Games = [.. library.Games.Select(g => g.Id == id ? g with { Hidden = false } : g)],
            Installations = gone ? [.. library.Installations.Select(i => i.State == InstallState.Missing && resolve(i.GameId) == id ? i with { State = InstallState.Offline } : i)] : library.Installations
        };
    }

    // A game started through a store has the program of the store here. That one says nothing about the game.
    internal bool OwnProgram => SaveNames.Below(Folder, Program);

    // Library is every game Sofaro knows, for the twins.
    public static SaveGame Of(Game game, string[]? oldIds = null, string? appId = null, IEnumerable<Game>? library = null, string? consoleId = null) => new(game.Id, game.Title ?? game.Id,
        game.Executable, game.InstallFolder, ContentOf(game), game.ProcessName, game.Exclude, oldIds, appId, CoreOf(game), Twin(game, library ?? []), consoleId)
    { Others = library?.Where(other => other.Id != game.Id && ContentOf(other) == null).Select(other => new Neighbour(other.Executable, other.InstallFolder, other.ProcessName)).ToArray() };

    private static string? ContentOf(Game game) => game.Arguments.LastOrDefault(Path.IsPathFullyQualified);

    private static string? CoreOf(Game game) => Array.IndexOf(game.Arguments, "-L") is >= 0 and var at && at + 1 < game.Arguments.Length
        ? Path.GetFileNameWithoutExtension(game.Arguments[at + 1]) : null;

    private static string[]? Twin(Game game, IEnumerable<Game> library)
    {
        if (CoreOf(game) is not { } core || ContentOf(game) is not { } content) return null;
        string[] twins = [.. library.Where(other => other.Id != game.Id && string.Equals(CoreOf(other), core, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(other.Executable, game.Executable, StringComparison.OrdinalIgnoreCase) && ContentOf(other) is { } file &&
            string.Equals(Path.GetFileNameWithoutExtension(file), Path.GetFileNameWithoutExtension(content), StringComparison.OrdinalIgnoreCase))
            .Select(other => other.Title ?? other.Id).Distinct().Order(StringComparer.CurrentCulture)];
        return twins.Length == 0 ? null : twins;
    }
}

public readonly record struct PlayedSession(DateTimeOffset Started, DateTimeOffset Ended);

// One folder that can hold saves. Key stays the same when the folder moves, so a restore finds its way.
// Unit: 0 means the whole folder belongs to the game. 1 and more: it belongs to several games, and that many
// parts of a path together are the save of one. Shared names files that hold the saves of several games.
public sealed record SavePlace(string Key, string Folder, string Found, int Unit = 0, string[]? Only = null, string[]? Shared = null,
    bool Deep = true, bool Rest = false, string Part = SaveParts.Saves)
{
    // Files that lie in the folder and are no save, for example logs.
    public string[]? Except { get; init; }
    // Another game of the library uses this folder too, so not everything in it belongs to this game.
    internal bool Contested { get; init; }
    // Files that are stored too, but prove no save: a note of the launcher, achievements of a Steam emulator.
    public string[]? Minor { get; init; }
}

public static class SaveParts
{
    // Written into backups. Never rename one.
    public const string Saves = "saves", Mods = "mods", Rest = "unassigned";
}

// Finds more places, for example with an external program like Ludusavi. It only names folders:
// copying, checking and restoring stay here.
public interface IExtraSavePlaces
{
    // On a worker. A missing or broken program is a Problem, never an exception.
    ExtraSavePlaces Find(SaveGame game, CancellationToken stop);
}

public sealed record ExtraSavePlaces(SavePlace[] Places, string? Problem = null);

// Unclear is also written for a file in a folder that two games use, when nothing proves that it belongs to this one. It is in the
// backup, but it is no claim, and a restore asks before it touches it.
public enum SaveOwner { Game, Shared, Unclear }
public enum PlaceState { Read, Absent, TooLarge, Partial, Unreadable }
public enum SaveTrouble { Locked, Unreadable, TooLarge, Link, BadName, Changing, Missing, Clock, Tool, NoRoom }

// Anything that is not in a backup although it belongs there. The app must show it.
public sealed record SaveProblem(SaveTrouble Kind, string Path, string? Detail = null)
{
    // Detail of Unreadable when the whole drive is missing. Path is the drive then, and it can come back.
    internal const string NoDrive = "The drive is not there";

    // Set when it is not about the save itself, but about the mods or about files of no known game.
    public string? Part { get; init; }

    [JsonIgnore]
    public string Text => Kind switch
    {
        SaveTrouble.Unreadable when Detail == NoDrive => $"{NoDrive}: {Path}",
        SaveTrouble.Locked => $"In use by another program: {Path}",
        SaveTrouble.Unreadable => $"Could not be read: {Path}",
        SaveTrouble.TooLarge => $"Too large for a backup: {Path} ({Detail})",
        SaveTrouble.Link => $"Leads to another place and was left out: {Path}",
        SaveTrouble.BadName => $"The name cannot be stored: {Path}",
        SaveTrouble.Changing => $"Was still changing: {Path}",
        SaveTrouble.Missing => $"Was part of the last good backup, now it is not found or not used: {Path}",
        SaveTrouble.NoRoom => $"No room on the drive for backups: {Path}",
        SaveTrouble.Clock => "The clock was changed. Some saves could not be matched to the game.",
        _ => $"Some save folders could not be looked up: {Detail}"
    };
}

// Automatic: after playing. Manual: by the player. Snapshot: made while playing, never counts as good.
// BeforeRestore and Conflict: what a restore found.
public enum BackupKind { Automatic, Manual, Snapshot, BeforeRestore, Conflict }

public sealed record PlaceNote(string Key, string Folder, string Found, PlaceState State)
{
    // What makes it this place and no other. The key alone is not enough: a second copy of the emulator or a new version of the
    // game has the same key in another folder, with another save in it. Only a restore goes by the key, into the folder of today.
    internal (string, string) Place => (Key, Folder.ToUpperInvariant());
}

public sealed record FileNote(int Place, string Path, long Length, string Sha256, DateTime Modified, bool ReadOnly, SaveOwner Owner);

// sofaro-backup.json inside every backup. It can be read without Sofaro. Unclear names what lay in the same folders
// and belonged to no known game then: a restore leaves it alone, whoever it belongs to now.
// Former are places of which only an older backup has files, for example those of another emulator. Kept are the single files.
// Also are games that were joined into this one then. After they are separated again it is a backup of them too.
// Unseen are older backups that another program held when this one was made. What only they have is named by the next one that can read them.
public sealed record SaveNote(int Format, string GameId, string Title, string Part, DateTimeOffset Time, BackupKind Kind, bool Complete,
    string Fingerprint, PlaceNote[] Places, FileNote[] Files, string[] Unclear, SaveProblem[] Problems, PlaceNote[]? Former = null, KeptFile[]? Kept = null, string[]? Also = null, string[]? Unseen = null);

// A file that only an older backup has, so the last backup with it stays. Gone: it is really not there any more. Otherwise
// it could not be read, or it lies in a folder the game does not use now.
public sealed record KeptFile(string Key, string Folder, string Path, bool Gone = false)
{
    internal (string, string, string) Id => IdOf(Key, Folder, Path);
    internal static (string, string, string) IdOf(string key, string folder, string path) => (key, folder.ToUpperInvariant(), path.ToUpperInvariant());
}

// Number decides the order, because a clock can go backwards. Note is null when the file cannot be read.
// Held: only not right now, for example because another program has it open. It can be a good one.
public sealed record BackupVersion(string File, int Number, SaveNote? Note, bool Pinned, bool Held = false)
{
    public bool Good => Note is { Complete: true, Kind: not BackupKind.Snapshot };
}

// See SaveGame.OldNames, the newest first. In a file of its own, because without it a save under an old name is no longer found.
public sealed record SaveNamesNote(string[] Names, bool Lost = false);

// Lies at a game that was joined into others: under which ids it was backed up then.
public sealed record SaveJoinedNote(string[] Ids);

// What the details screen shows without opening a backup. Good is when the saves of the game were last known to be safe.
// Names is a second copy of the note above.
public sealed record SaveStatus(DateTimeOffset? Good, DateTimeOffset Checked, BackupOutcome Outcome, SaveProblem[] Problems, string? Message = null, string[]? Names = null, SaveLoss[]? Losses = null, DateTimeOffset? Played = null);

// News for the player, said once: files are gone from the save, or one has become much smaller, as after "New game" in an old
// slot. Path is the first of them, Kept the time of the backup that still has it. That one is not cleaned away.
public sealed record SaveLoss(string Path, int Files, bool Smaller, DateTimeOffset Kept);

public enum BackupOutcome { Stored, Incomplete, Unchanged, NoSaves, StillRunning, RestoreOpen, Busy, Failed, Stopped }

// Owes: the save is safe, but another part of the game could not be stored, so its session stays due.
public sealed record BackupResult(BackupOutcome Outcome, SaveProblem[] Problems, BackupVersion? Version = null, string? Message = null, bool LowSpace = false, bool Owes = false, SaveLoss[]? Losses = null);

// Sessions whose saves are not backed up yet.
public sealed record DueBackup(string GameId, PlayedSession[] Sessions);

public enum RestoreOutcome
{
    Restored, NothingToDo, Undone,
    // Nothing was changed:
    Running, Damaged, OtherGame, PlaceUnknown, GameGone, DriveAway, NeedsShared, NeedsIncomplete, NoSafetyCopy, Changed, NoSpace, Busy, RestoreOpen, OtherDue, Failed, Stopped,
    // Some files are new and some are old. Finish or Undo it before the game starts.
    Interrupted
}

// Shared and Incomplete are answers of the player to what the preview says.
public readonly record struct RestoreChoice(bool Shared = false, bool Incomplete = false);

// Paths are full. Shared files hold saves of other games too, OtherGames are the ones known by name.
// Message names what stands in the way: the program that runs, or the folder nobody knows any more.
// Left are files and folders that stay as they are, because they belong to no known game or could not be looked at.
public sealed record RestorePreview(RestoreOutcome? Refused, string[] Written, string[] SetAside, string[] Shared, string[] OtherGames,
    string[] Left, SaveProblem[] Problems, string? Message = null)
{
    // The game that saves in the same folder and has no backup of its last session yet. Its files could not be told from those of this game.
    // Without OtherDue it only stands in the way of the shared files.
    internal string? WaitsFor { get; init; }
    // The shared files are no memory card, but lie in a folder that other games use too.
    public bool Folder { get; init; }
}

// Shared: files of other games went back too, so taking it back has to do the same.
public sealed record RestoreResult(RestoreOutcome Outcome, string? Message = null, BackupVersion? Safety = null, string[]? Left = null,
    bool Shared = false)
{
    // Files that other games use too were left as they are, and they are not like those in the backup.
    public bool Differs { get; init; }
    // Something else wrote a save during the restore. That one is a backup of its own now, or it will be at the next start.
    public bool Second { get; init; }
}

public sealed record RestoreItem(string Key, string Root, string Path, string? New, string? Old, string? NewEntry, string? OldEntry,
    DateTime Modified = default, bool ReadOnly = false, DateTime OldModified = default, bool OldReadOnly = false, SaveOwner Owner = SaveOwner.Unclear);

// Version and Safety are paths below the folder of the backups. BackupId and Part say whose backups they are: those of
// unassigned files belong to the emulator, not to the game that was chosen. Made are the folders that were not there before. If they
// are empty at the end they go again: an empty save folder would pass for a player who deleted everything. Null in older notes.
public sealed record RestoreJournal(int Format, string Id, string GameId, string Title, DateTimeOffset Time, string Version, string Safety,
    string BackupId, string Part, bool Done, RestoreItem[] Items, string[]? Made = null);

// A restore that was cut off. Without a game its own note is damaged. Without an id nobody could look: the folder of the
// backups cannot be read, so there may be one. Ask again before a game starts.
// Away: the drive with its saves is not there, so it can neither be finished nor taken back now.
public sealed record OpenRestore(string Id, string GameId, string Title, DateTimeOffset Time, bool Away = false);

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(SaveNote))]
[JsonSerializable(typeof(SaveStatus))]
[JsonSerializable(typeof(SaveNamesNote))]
[JsonSerializable(typeof(SaveJoinedNote))]
[JsonSerializable(typeof(DueBackup))]
[JsonSerializable(typeof(RestoreJournal))]
internal sealed partial class SaveJson : JsonSerializerContext;
