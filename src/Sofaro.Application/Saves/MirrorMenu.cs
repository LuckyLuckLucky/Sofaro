using System.Globalization;
using Sofaro.Core;

namespace Sofaro.Application.Saves;

public sealed record MirrorPlace(string Name, string Folder, bool Cloud);

/// <summary>The page "Copies of your backups": where a second copy of every backup goes. Painted like the settings.</summary>
public sealed class MirrorMenu
{
    private readonly Settings settings;
    private MirrorPlace[]? places;
    private string? chosen;
    private MirrorResult? last;
    private bool working, failed, sure;
    private int row;

    public SettingsView View { get; private set; }

    public MirrorMenu(Settings settings)
    {
        this.settings = settings;
        View = Build();
    }

    // Found: the folders on this PC. A folder that was chosen and is not among them stays in the list, or nobody could see where the copies are.
    public void Take(MirrorPlace[] found, string? now)
    {
        chosen = now;
        places = now == null || found.Any(one => Same(one.Folder, now)) ? found : [.. found, new(Say.It("Another folder"), now, false)];
        row = Math.Clamp(now == null ? row : 1 + Array.FindIndex(places, one => Same(one.Folder, now)), 0, places.Length);
        View = Build();
    }

    // What the last round did. Busy: one is on its way.
    public void Update(MirrorResult? result, bool busy)
    {
        if (result == last && busy == working) return;
        (last, working) = (result, busy);
        View = Build();
    }

    public void Chosen(string? folder, bool saved)
    {
        failed = !saved;
        if (saved) chosen = folder;
        View = Build();
    }

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, places?.Length ?? 0);
        if (next == row) return;
        (row, sure, failed) = (next, false, false);
        View = Build();
    }

    // The folder that is to be used, or none. Changed is false while the player still has to say yes.
    public (bool Changed, string? Folder) Accept()
    {
        if (places == null) return default;
        var folder = row == 0 ? null : places[row - 1].Folder;
        if (folder == null ? chosen == null : chosen != null && Same(folder, chosen)) return default;
        // Switching it off deletes nothing, so nobody has to be asked.
        if (folder != null && !sure)
        {
            sure = true;
            View = Build();
            return default;
        }
        sure = false;
        View = Build();
        return (true, folder);
    }

    // False: the page closes.
    public bool Back()
    {
        if (!sure) return false;
        sure = false;
        View = Build();
        return true;
    }

    // For the row in the settings.
    public static string Row(string? folder, MirrorResult? result) => folder == null ? Say.It("Off") : result?.State switch
    {
        MirrorState.Away => Say.It("Folder not found"), MirrorState.Full => Say.It("No room"), MirrorState.Failed => Say.It("Not complete"), _ => Say.It("On")
    };

    private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private SettingsLine[] Lines()
    {
        if (places == null) return [new(Say.It("Looking…"), "", "")];
        var off = new SettingsLine(Say.It("No copies"), chosen == null ? Say.It("Chosen") : "", Say.It("The backups lie only on this PC. Copies that were made before stay where they are."), Opens: true);
        return [off, .. places.Select((one, i) => new SettingsLine(one.Name, sure && row == i + 1 ? Say.It("Copy to it?") : chosen != null && Same(one.Folder, chosen) ? working ? Say.It("Copying…") : Say.It("Chosen") : "", Help(one, sure && row == i + 1), Opens: true))];
    }

    private string Help(MirrorPlace one, bool asks)
    {
        if (failed) return Say.It("This could not be saved. Try it again.");
        if (asks) return one.Cloud ? Say.It($"Your saves will lie in {one.Folder}, and its program sends them to its cloud. Everybody who can open that cloud can open them.")
            : Say.It($"Your saves will lie in {one.Folder} as well.");
        if (chosen == null || !Same(one.Folder, chosen)) return Say.It($"After each backup a copy goes to {one.Folder}. The backups of Sofaro stay where they are.");
        if (last == null || last.State == MirrorState.Off) return Say.It($"The copies go to {one.Folder}.");
        var there = last.Files == 1 ? Say.It("1 backup") : Say.It($"{last.Files} backups");
        var size = (last.Bytes / (1024d * 1024d)).ToString(last.Bytes < 10 << 20 ? "0.0" : "0", CultureInfo.InvariantCulture);
        return last.State switch
        {
            MirrorState.Away => Say.It($"{one.Folder} is not there right now. The copies follow when it is back."),
            MirrorState.Full => Say.It($"There is no room left. {there} are copied, {last.Left} or more are missing."),
            MirrorState.Failed => Say.It($"{there} are copied, {last.Left} could not be written. Sofaro tries it again."),
            _ when last.Left > 0 => Say.It($"{there} are copied, {size} MB. {last.Left} were changed there by somebody else, and Sofaro leaves them alone."),
            _ => Say.It($"{there} are copied, {size} MB, in {one.Folder}.")
        };
    }

    private SettingsView Build() => new(0, Lines(), row, settings, false,
        places == null ? [(HintKey.Back, Say.It("Back"))] : [(HintKey.Accept, sure ? Say.It("Yes") : Say.It("Choose")), (HintKey.Back, sure ? Say.It("No") : Say.It("Back"))])
    { Heading = Say.It("Copies of your backups"), Back = "Settings", Groups = [Say.It("Where to")] };
}
