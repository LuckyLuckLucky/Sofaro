using Sofaro.Core;

namespace Sofaro.Application.Saves;

// What the restore screen can ask for, for one game. The answers come from a worker.
public interface IGameSaves
{
    Task<SavedVersions> Versions();
    Task<RestorePreview> Look(BackupVersion version);
    Task<RestoreResult> Restore(BackupVersion version, RestoreChoice choice);
    Task<RestoreResult> Finish(string cut);
    Task<RestoreResult> Undo(string cut);
    Task<bool> GiveUp(string cut);
}

// Cut is a restore that was cut off and stands in the way. Before anything else it is finished or taken back. Elsewhere: at
// another game that saves in the same folder. Unreadable: the folder with the backups, so nobody knows what is there.
public sealed record SavedVersions(BackupVersion[] Versions, OpenRestore? Cut, bool Elsewhere = false, bool Unreadable = false);

// "Restore a save": choose a version, see what would happen, hold the button. It uses the settings screen.
// "Restore" is never selected beforehand, and a short press does nothing.
public sealed class RestoreMenu
{
    public const int HoldMs = 1000;

    private enum Page { Reading, List, Preview, Cut, Working, Result }
    private sealed record Item(string Name, string Value, string Help, Action? Press = null, bool Hold = false, string? Hint = null, bool Switch = false);

    private readonly IGameSaves saves;
    private readonly string title;
    private readonly TimeProvider clock;
    private Page page = Page.Reading;
    private SavedVersions? found;
    private BackupVersion? version;
    private RestorePreview? preview;
    private RestoreResult? result;
    private RestoreChoice choice;
    private bool failed; // Ending it was tried and cut off again.
    private bool ending; // The result is that of a cut-off restore, so the save was half old and half new before.
    private Action? poll; // Looks whether the worker has answered.
    private Item[] items = [];
    private int row;
    private long now;
    private long? held;

    public SettingsView View { get; private set; }

    public RestoreMenu(IGameSaves saves, string title, TimeProvider clock)
    {
        (this.saves, this.title, this.clock) = (saves, title, clock);
        View = null!; // Read builds it.
        Read();
    }

    // For screen.csv: only places, no names.
    public string Trace => $"Saves/{page}/{row}" + (page == Page.Result ? $"/{result!.Outcome}" : page == Page.Preview ? $"/{preview!.Refused?.ToString() ?? "Possible"}" : "");

    // The player left with A on "Not now". The same as Back when it says false.
    public bool Left { get; private set; }

    // While files are swapped, nobody leaves this screen.
    public bool Busy => page == Page.Working;

    // Everything but the list: a question about the save, a restore that runs, or what came of it.
    public bool Asks => page is not (Page.List or Page.Reading);

    // Once per frame. Accept says whether the button is down.
    public void Tick(long time, bool accept)
    {
        now = time;
        poll?.Invoke();
        if (held is not { } since) return;
        if (!accept) Release();
        else if (now - since >= HoldMs)
        {
            held = null;
            items[row].Press!();
        }
    }

    // A controller is gone, or another window is in front: whatever was held means nothing.
    public void Release()
    {
        if (held == null) return;
        held = null;
        Build();
    }

    public void Move(int step)
    {
        if (held != null) return;
        int next = Math.Clamp(row + step, 0, items.Length - 1);
        if (next == row) return;
        row = next;
        Build();
    }

    public void Change(int step)
    {
        if (items[row].Switch) items[row].Press!();
    }

    public void Accept()
    {
        if (items[row] is not { Press: { } press } item) return;
        if (!item.Hold) press();
        else if (held == null)
        {
            held = now;
            Build();
        }
    }

    private void Leave() => Left = !Back();

    // False: this screen is done.
    public bool Back()
    {
        held = null;
        if (Busy) return true;
        if (page is Page.Preview && found is { Cut: null }) Go(Page.List, Math.Max(0, Array.IndexOf(found.Versions, version)));
        else if (page is Page.Result && result!.Outcome is not RestoreOutcome.Restored) Read();
        else return false;
        return true;
    }

    // Steps

    private void Ask<T>(Page meanwhile, Task<T> answer, Action<T?> then)
    {
        Go(meanwhile);
        poll = () =>
        {
            if (!answer.IsCompleted) return;
            poll = null;
            then(answer.IsCompletedSuccessfully ? answer.Result : default);
        };
    }

    private void Read() => Ask(Page.Reading, saves.Versions(), answer =>
    {
        found = answer ?? new([], null, Unreadable: true);
        choice = default;
        ending = false;
        Go(found.Cut != null ? Page.Cut : Page.List);
    });

    private void Look(BackupVersion wanted)
    {
        version = wanted;
        choice = default;
        Ask(Page.Reading, saves.Look(wanted), answer =>
        {
            preview = answer ?? new(RestoreOutcome.Failed, [], [], [], [], [], []);
            if (preview.Refused == RestoreOutcome.RestoreOpen) Read();
            else Go(Page.Preview);
        });
    }

    private void Run(Func<Task<RestoreResult>> work) => Ask(Page.Working, work(), answer =>
    {
        result = answer ?? new(RestoreOutcome.Failed);
        // One more question of the same version, not the end.
        if (result.Outcome is RestoreOutcome.NeedsShared or RestoreOutcome.NeedsIncomplete && preview != null)
        {
            preview = preview with { Refused = result.Outcome };
            Go(Page.Preview);
        }
        else if (result.Outcome is RestoreOutcome.Interrupted or RestoreOutcome.RestoreOpen)
        {
            failed = true;
            Read();
        }
        else Go(Page.Result);
    });

    private void End(Func<Task<RestoreResult>> work)
    {
        ending = true;
        Run(work);
    }

    private void Restore()
    {
        choice = new(choice.Shared || preview!.Refused == RestoreOutcome.NeedsShared, choice.Incomplete || preview!.Refused == RestoreOutcome.NeedsIncomplete);
        Run(() => saves.Restore(version!, choice));
    }

    // Picture

    private void Go(Page next, int select = 0)
    {
        page = next;
        held = null;
        row = select;
        Build();
    }

    private void Build()
    {
        items = page switch
        {
            Page.List => List(),
            Page.Preview => Preview(),
            Page.Cut => Cut(found!.Cut!),
            Page.Result => Result(),
            Page.Working => [new("Please wait", "", "Restoring your save. Please do not turn off the PC.")],
            _ => [new("Looking…", "", "Sofaro reads the backups of this game.")]
        };
        row = Math.Min(row, items.Length - 1);
        var current = items[row];
        (HintKey, string)[] hints =
        [
            .. current.Press == null ? Array.Empty<(HintKey, string)>() : [current.Switch ? (HintKey.Change, "Change") : (HintKey.Accept, current.Hint ?? "Select")],
            .. Busy ? Array.Empty<(HintKey, string)>() : [(HintKey.Back, "Back")]
        ];
        View = new(0, [.. items.Select((item, i) => new SettingsLine(item.Name, i == row && held != null ? "Keep holding…" : item.Value, item.Help,
            Less: item.Switch && choice.Shared, More: item.Switch && !choice.Shared, Opens: item.Press != null && !item.Switch))], row, new(), false, hints)
        { Heading = "Saves", Back = title, Groups = ["Saves"] };
    }

    private string When(DateTimeOffset at) => SaveTexts.When(at, clock.GetUtcNow(), clock.LocalTimeZone);
    private static string Upper(string text) => char.ToUpperInvariant(text[0]) + text[1..];
    private static string Files(int number) => number == 1 ? "1 file" : $"{number} files";

    private Item[] List()
    {
        if (found!.Unreadable) return [new("Try again", "", "The backups cannot be read right now.", Read)];
        if (found.Versions.Length == 0) return [new("No backups yet", "", "After you have played, Sofaro makes a copy of your save by itself.")];
        return [.. found.Versions.Select(v => v.Note is not { } note
            ? v.Held ? new Item("Not readable", "", "Another program uses this backup, so it cannot be read right now. It is probably fine.", Read, Hint: "Try again")
            : new Item("Damaged", "", "This backup is damaged and cannot be used. Your save was not touched.")
            : new Item(Upper(When(note.Time)), Kind(v, note), $"{Files(note.Files.Length)}, {Size(note.Files.Sum(f => f.Length))}. You see first what would happen.", () => Look(v)))];
    }

    private static string Kind(BackupVersion version, SaveNote note) => note.Kind == BackupKind.Conflict ? "Second version" : !note.Complete ? "Not complete" : note.Kind switch
    {
        BackupKind.Automatic => version.Pinned ? "Kept" : "After playing",
        BackupKind.Manual => "By you",
        BackupKind.Snapshot => "While playing",
        _ => "Before a restore"
    };

    private static string Size(long bytes) => bytes < 1 << 20 ? $"{Math.Max(1, bytes >> 10)} KB" : $"{bytes >> 20} MB";

    private Item[] Preview()
    {
        var plan = preview!;
        var time = When(version!.Note!.Time);
        Item no = new("Not now", "", "Your save stays as it is.", Leave);
        Item again = new("Try again", "", "", () => Look(version));
        string? wrong = plan.Refused switch
        {
            RestoreOutcome.Running => $"{(string.IsNullOrEmpty(plan.Message) ? "The game" : plan.Message)} is still running. Close it first, then the save can be restored.",
            RestoreOutcome.Damaged => "This backup is damaged and cannot be used. Your save was not touched.",
            RestoreOutcome.OtherGame => "This backup belongs to another game.",
            RestoreOutcome.PlaceUnknown => $"Sofaro does not know where this save belongs any more. The backup says {plan.Message}.",
            RestoreOutcome.GameGone => "The folder of this game is not there, so the save has no place. Install the game first, then the save can be restored.",
            RestoreOutcome.DriveAway => "The drive with this game or its saves is not there. Connect it first, then the save can be restored.",
            RestoreOutcome.OtherDue => $"{plan.Message} saves in the same folder, and its last save is not backed up yet. Sofaro does that first, so that nothing of it is lost.",
            RestoreOutcome.Stopped => "Sofaro stopped looking. Nothing was changed.",
            null or RestoreOutcome.NeedsShared or RestoreOutcome.NeedsIncomplete => null,
            _ => "The backup cannot be read right now. Nothing was changed."
        };
        if (wrong != null)
            return plan.Refused is RestoreOutcome.Damaged or RestoreOutcome.OtherGame or RestoreOutcome.PlaceUnknown ? [no with { Help = wrong }] : [no with { Help = wrong }, again with { Help = wrong }];
        var names = plan.OtherGames.Length == 0 ? "" : $": {string.Join(", ", plan.OtherGames.Take(3))}{(plan.OtherGames.Length > 3 ? $" and {plan.OtherGames.Length - 3} more" : "")}";
        var shared = plan.Folder ? $"These files can belong to other games too{names}. All of them go back to {time}." : $"This memory card holds the saves of other games too. They all go back to {time}{names}.";
        bool card = plan.Refused == RestoreOutcome.NeedsShared || choice.Shared;
        int missing = version.Note.Problems.Length;
        // SAFE-15: never offered as if it were certain.
        var playing = version.Note.Kind == BackupKind.Snapshot ? " This copy was made while the game was running, so it can be half written." : "";
        List<Item> rows =
        [
            no,
            new("Restore", time, version.Note.Kind == BackupKind.Conflict && !card
                    ? $"Something else wrote this version while a save was restored {time}. Only {(plan.Written.Length == 1 ? "this one file changes" : "its own files change")}. What you have now is kept as a copy first."
                    : plan.Refused == RestoreOutcome.NeedsIncomplete
                    ? $"This backup is not complete. {(missing == 1 ? "1 thing was" : $"{missing} things were")} missing when it was made.{playing} What you have now is kept as a copy first."
                    : card ? shared + playing : $"Your save goes back to {time}.{playing} What you have now is kept as a copy first.",
                Restore, Hold: true, Hint: "Hold to restore")
        ];
        if (plan.Shared.Length > 0 && plan.Refused != RestoreOutcome.NeedsShared)
            rows.Add(new(plan.Folder ? "Shared files too" : "Memory card too", choice.Shared ? "Yes" : "No", shared, () =>
            {
                choice = choice with { Shared = !choice.Shared };
                Build();
            }, Switch: true));
        rows.Add(new("Goes back", Files(plan.Written.Length + (card ? plan.Shared.Length : 0)), "These files of your save are replaced by the ones from the backup."));
        if (plan.SetAside.Length > 0) rows.Add(new("Newer files", Files(plan.SetAside.Length), "The backup does not have them, so they are taken out. The copy keeps them."));
        if (plan.Left.Length > 0) rows.Add(new("Stays as it is", Files(plan.Left.Length), "They belong to no known game or can be those of another one, or they could not be looked at."));
        return [.. rows];
    }

    private Item[] Cut(OpenRestore cut)
    {
        if (found!.Elsewhere)
            return
            [
                new("Not now", "", $"Restoring the save of {cut.Title} was cut off, and both games save in the same place. Finish it there first.", Leave),
                new("Leave it as it is", "", $"For when {cut.Title} is gone. Its save may stay half old and half new. Nothing is deleted.",
                    () => Ask(Page.Reading, saves.GiveUp(cut.Id), _ => Read()), Hold: true, Hint: "Hold to leave it")
            ];
        if (cut.GameId == "")
            return
            [
                new("Not now", "", "An earlier restore was cut off, and its note cannot be read. Until you decide, no save is backed up.", Leave),
                new("Leave it as it is", "", "A save may stay half old and half new. Nothing is deleted, and the backups go on.",
                    () => Ask(Page.Reading, saves.GiveUp(cut.Id), _ => Read()), Hold: true, Hint: "Hold to leave it")
            ];
        if (cut.Away)
            return
            [
                new("Not now", "", "The restore was cut off, and the drive with this save is not there. Connect the drive, then you can finish it or take it back.", Leave),
                new("Leave it as it is", "", "For when the drive does not come back. The save on it may stay half old and half new. Nothing is deleted.",
                    () => Ask(Page.Reading, saves.GiveUp(cut.Id), _ => Read()), Hold: true, Hint: "Hold to leave it")
            ];
        string half = failed ? "It did not work. Your save is still half old and half new. Try it again, or the other way."
            : "The restore was cut off, so your save is half old and half new. Finish it or take it back before you play.";
        return
        [
            new("Finish the restore", "", half, () => End(() => saves.Finish(cut.Id))),
            new("Take it back", "", half, () => End(() => saves.Undo(cut.Id))),
            new("Leave it as it is", "", "Your save may stay half old and half new. Both versions are in the backups of this game.",
                () => Ask(Page.Reading, saves.GiveUp(cut.Id), _ => Read()), Hold: true, Hint: "Hold to leave it")
        ];
    }

    private Item[] Result()
    {
        var (outcome, message, safety, _, card) = result!;
        const string shared = " Files that other games use too were not put back.", second = " Something else wrote a save meanwhile. It is in the list as a second version.";
        var time = version?.Note is { } note ? When(note.Time) : "";
        const string half = "Your save is still half old and half new.";
        string text = outcome switch
        {
            RestoreOutcome.Running when ending => $"{(string.IsNullOrEmpty(message) ? "A game" : message)} is running. Close it first. {half}",
            RestoreOutcome.DriveAway when ending => $"The drive with this save is not there. Connect it first. {half}",
            RestoreOutcome.GameGone when ending => $"The folder of this game is not there. Install the game first. {half}",
            not (RestoreOutcome.Restored or RestoreOutcome.Undone or RestoreOutcome.NothingToDo) when ending => $"It did not work. {half}",
            RestoreOutcome.Restored => time == "" ? "Your save is complete again. The one from before is kept." : $"Your save is back to {time}. The one from before is kept.",
            RestoreOutcome.NothingToDo when result.Differs => "The files that only this game uses are already like this backup." + shared,
            RestoreOutcome.NothingToDo => "Your save is already exactly like this backup.",
            RestoreOutcome.Undone => "Taken back. Your save is as it was before.",
            RestoreOutcome.Running => $"{(string.IsNullOrEmpty(message) ? "A game" : message)} is running. Nothing was changed.",
            RestoreOutcome.Changed => "Your save changed while Sofaro was preparing. Nothing was restored. Look at it again and decide.",
            RestoreOutcome.NoSafetyCopy => "Sofaro could not copy your current save first, so nothing was changed.",
            RestoreOutcome.NoSpace => "There is not enough space to restore this save and to keep a copy of the current one. Nothing was changed.",
            RestoreOutcome.OtherDue => $"{message} saves in the same folder, and its last save is not backed up yet. Nothing was changed. Try again in a moment.",
            RestoreOutcome.Busy => "Another backup is just being made. Try again in a moment.",
            RestoreOutcome.Stopped => "Stopped. Your save is as it was before.",
            RestoreOutcome.Damaged => "This backup is damaged and cannot be used. Your save was not touched.",
            RestoreOutcome.OtherGame => "This backup belongs to another game.",
            RestoreOutcome.PlaceUnknown => "Sofaro does not know where this save belongs any more. Nothing was changed.",
            RestoreOutcome.GameGone => "The folder of this game is not there, so nothing was changed. Install the game first.",
            RestoreOutcome.DriveAway => "The drive with this game or its saves is not there, so nothing was changed. Connect it first.",
            _ => "It did not work, and your save is as it was before."
        };
        if (outcome == RestoreOutcome.Restored && result.Differs) text += shared;
        if (result.Second) text += second;
        Item done = new("Done", "", text, Read);
        return outcome == RestoreOutcome.Restored && safety != null
            ? [done, new("Take back", "", "The save from before comes back, and this one is kept as a copy.", () =>
                {
                    version = safety;
                    ending = false;
                    Run(() => saves.Restore(safety, new(Shared: choice.Shared || card, Incomplete: true)));
                }, Hold: true, Hint: "Hold to take back")]
            : [done];
    }
}
