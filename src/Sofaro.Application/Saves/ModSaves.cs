using Sofaro.Core;

namespace Sofaro.Application.Saves;

// Before the mods of a game are changed for the first time, and before every change to another set. The second time there is most often nothing new to store.
public static class ModSaves
{
    // Null: a good backup is there. Otherwise what the player has to know before they say yes. Can: this Sofaro makes backups at all. Told: they have
    // changed mods of this game before, so they know already that there is nothing to back up.
    public static string? Reason(bool can, BackupResult? result, bool told = false) => told && (!can || result?.Outcome == BackupOutcome.NoSaves) ? null : !can ? Say.It("Sofaro makes no backups right now. A mod can change a save for good. Go on without a backup?") : result?.Outcome switch
    {
        BackupOutcome.Stored or BackupOutcome.Unchanged => null,
        BackupOutcome.NoSaves => Say.It("Sofaro finds no save of this game, so it cannot back one up. A mod can change a save for good. Go on?"),
        BackupOutcome.StillRunning => Say.It("The game or a part of it is still running, so its save could not be backed up. Go on without a backup?"),
        BackupOutcome.RestoreOpen or BackupOutcome.Busy => Say.It("A restore is not finished, so the save could not be backed up. Go on without a backup?"),
        _ => Say.It("The save could not be backed up completely. A mod can change a save for good. Go on without a backup?")
    };
}
