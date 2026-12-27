namespace Sofaro.Core;

/// <summary>"Which one?" before the start of a game that the player has joined out of several consoles. The one from the last time stands first, so A twice
/// is always enough. Painted like the settings.</summary>
public sealed class VersionMenu
{
    private readonly Settings settings;
    private readonly string title;
    private readonly (string Installation, string Console)[] all;
    private int row;

    public SettingsView View { get; private set; }

    public VersionMenu(Settings settings, string title, (string Installation, string Console)[] all)
    {
        (this.settings, this.title, this.all) = (settings, title, all);
        View = Build();
    }

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, all.Length - 1);
        if (next == row) return;
        row = next;
        View = Build();
    }

    public string Chosen => all[row].Installation;
    // Nothing has to be saved for the one that starts anyway.
    public bool Same => row == 0;

    private SettingsView Build() => new(0, [.. all.Select((one, i) => new SettingsLine(one.Console, i == 0 ? Say.It("Last choice") : "", Say.It("Each of them has saves of its own. Your hours are counted together."), Opens: true))], row, settings, false,
        [(HintKey.Accept, Say.It("Play")), (HintKey.Back, Say.It("Back"))])
    { Heading = title, Back = "Back", Groups = [Say.It("Play it on")] };
}
