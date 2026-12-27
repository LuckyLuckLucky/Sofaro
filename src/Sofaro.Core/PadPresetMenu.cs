namespace Sofaro.Core;

/// <summary>The page "Keys for the controller" of one game. First the kind, then the speed, then every button with its key. Behind a button stand all keys. Painted like the settings.
/// Whether a game may have this page at all is decided before: never one with a guard against cheating.</summary>
public sealed class PadPresetMenu
{
    private readonly string game;
    private readonly bool playStation;
    private readonly IReadOnlyDictionary<string, string>? set; // The keys from the file of the game.
    private readonly Settings settings;
    private PadPart? open; // The button whose keys are seen.
    private int row, stood;

    public SettingsView View { get; private set; }

    /// <summary>Null: nothing is sent.</summary>
    public PadSetup? Setup { get; private set; }

    public PadPresetMenu(string game, PadSetup? setup, Settings settings, bool playStation, IReadOnlyDictionary<string, string>? set = null)
    {
        (this.game, Setup, this.settings, this.playStation, this.set) = (game, setup, settings, playStation, set);
        View = Build();
    }

    private PadPart[] Parts => Setup == null ? [] : [.. Setup.Preset.Binds.Keys.Order()];

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, View.Lines.Length - 1);
        if (next == row) return;
        row = next;
        View = Build();
    }

    // Left and right. False: there is nothing to change here, or nothing more.
    public bool Change(int step)
    {
        if (open != null || step == 0) return false;
        var before = Setup;
        if (row == 0)
        {
            // The first place is "Off". Another kind begins anew, only the speed is the taste of the player.
            int at = Array.FindIndex(PadPresets.All, one => one.Id == Setup?.Kind) + 1, next = Math.Clamp(at + step, 0, PadPresets.All.Length);
            if (next != at) Setup = next == 0 ? null : new(PadPresets.All[next - 1].Id, Setup?.Speed ?? PadSetup.Middle);
        }
        else if (row == 1) Setup = Setup!.Faster(step);
        if (Setup == before) return false;
        View = Build();
        return true;
    }

    // True: something was opened or chosen.
    public bool Accept()
    {
        if (open is { } part)
        {
            // The one it has already is no new choice.
            if (PcKeys.All[row].Id != Setup!.Binds(set)[part].Key) Setup = Setup.With(part, PcKeys.All[row].Id);
            (row, open) = (stood, null);
        }
        else
        {
            if (row < 2) return false;
            (stood, open) = (row, Parts[row - 2]);
            row = Math.Max(0, Array.FindIndex(PcKeys.All, one => one.Id == Setup!.Binds(set)[open.Value].Key));
        }
        View = Build();
        return true;
    }

    // The row back to what it was in the beginning.
    public bool Reset()
    {
        if (open != null || Setup == null) return false;
        var before = Setup;
        Setup = row switch { 0 => null, 1 => Setup with { Speed = PadSetup.Middle }, _ => Setup.With(Parts[row - 2], null) };
        if (Setup == before || Setup?.Line == before.Line) return false;
        View = Build();
        return true;
    }

    // False: the page closes.
    public bool Back()
    {
        if (open == null) return false;
        (row, open) = (stood, null);
        View = Build();
        return true;
    }

    private SettingsView Build()
    {
        var binds = Setup?.Binds(set);
        SettingsLine[] lines = open is { } one
            ? [.. PcKeys.All.Select(key => new SettingsLine(key.Name, "", Say.It($"{PadSetup.Button(one, playStation)} sends this key to the game.")))]
            : [new(Say.It("Kind of game"), Setup?.Preset.Name ?? Say.It("Off"), Setup == null
                    ? Say.It("For a game that knows only keyboard and mouse: Sofaro turns the controller into keys while it runs. Not for playing online.") : Setup.Preset.Help, Less: Setup != null, More: Setup?.Kind != PadPresets.All[^1].Id),
                .. Setup == null ? Array.Empty<SettingsLine>() :
                [
                    new(Setup.Preset.Pointer ? Say.It("Speed of the pointer") : Say.It("Speed of the view"), $"{Setup.Speed}", Say.It("How fast the stick moves the mouse. The game has a setting of its own for that too."), Less: Setup.Speed > PadSetup.Slowest, More: Setup.Speed < PadSetup.Fastest),
                    .. Parts.Select(part => Line(part, binds![part]))
                ]];
        row = Math.Clamp(row, 0, lines.Length - 1);
        return new(0, lines, row, settings, false, open != null ? [(HintKey.Accept, "Choose"), (HintKey.Back, "Back")]
            : row < 2 ? [(HintKey.Change, "Change"), (HintKey.Back, "Back"), (HintKey.Reset, "Reset to default")] : [(HintKey.Accept, "Other key"), (HintKey.Back, "Back"), (HintKey.Reset, "Reset to default")])
            { Groups = [game], Heading = open is { } button ? PadSetup.Button(button, playStation) : Say.It("Keys for the controller"), Back = open == null ? game : Say.It("Keys for the controller") };
    }

    private SettingsLine Line(PadPart part, PadBind bind)
    {
        string key = PcKeys.Of(bind.Key)!.Name, help = Setup!.Own?.ContainsKey(part) == true ? Say.It("Your own choice.")
            : bind.Action != null && set?.ContainsKey(bind.Action) == true ? Say.It("As it is set in the game.") : Say.It("As in most games of this kind.");
        if (bind is { Held: { } held, HeldDoes: { } does }) help += Say.It($" Held a little longer: {does}, {PcKeys.Of(held)!.Name}.");
        return new(PadSetup.Button(part, playStation), $"{bind.Does} · {key}", help, Opens: true);
    }
}
