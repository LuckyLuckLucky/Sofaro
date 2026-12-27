namespace Sofaro.Core;

// What the player wants done. On: the keys of all mods that are to be on after it.
public enum ModWork { Switch, Save, Forget }
public sealed record ModWish(ModWork Work, string[] On, string? Set = null, bool WithoutBackup = false);

/// <summary>The page "Mods" of one game: each mod with a switch, and the sets of the player. What moves files is asked for twice, except for a single
/// mod, which the same button takes back. Painted like the settings.</summary>
public sealed class ModsMenu
{
    public const int LongestName = 40;

    private readonly Settings settings;
    private readonly string game;
    private GameMod[] mods = [];
    private ModSet[] sets = [];
    private int group, row;
    private bool sure, forgets, working;
    private ModWish? unsaved; // It waits for a yes, because the save could not be backed up.
    private string? why, answer;

    public SettingsView View { get; private set; }
    // It asks something that must not be missed.
    public bool Asks => unsaved != null || working;

    public ModsMenu(Settings settings, string game, GameMod[] mods, ModSet[] sets)
    {
        (this.settings, this.game) = (settings, game);
        View = null!;
        Take(mods, sets);
    }

    public void Take(GameMod[] found, ModSet[] saved)
    {
        string? stood = View?.Lines[row].Name;
        (mods, sets, working) = ([.. found.OrderBy(one => one.Name, StringComparer.OrdinalIgnoreCase).ThenBy(one => one.Key, StringComparer.Ordinal)], saved, false);
        var lines = Lines();
        int same = Array.FindIndex(lines, line => line.Name == stood);
        // Two mods can have one name. Then the place counts.
        row = row < lines.Length && lines[row].Name == stood ? row : same >= 0 ? same : Math.Clamp(row, 0, lines.Length - 1);
        View = Build();
    }

    // Problem says why nothing, or not everything, was done.
    public void Answer(ModWish wish, string? problem)
    {
        working = false;
        answer = problem ?? wish.Work switch
        {
            ModWork.Save => Say.It("Saved as a set."),
            ModWork.Forget => Say.It("The set is forgotten. The mods stay as they are."),
            _ => null
        };
        View = Build();
    }

    // The save could not be backed up before the first change. Nothing goes on without a yes.
    public void AskWithout(ModWish wish, string reason)
    {
        (unsaved, why, working) = (wish with { WithoutBackup = true }, reason, false);
        View = Build();
    }

    public void Move(int step) => Select(group, Math.Clamp(row + step, 0, View.Lines.Length - 1));
    public void Section(int step) => Select(Math.Clamp(group + step, 0, 1), 0);

    private void Select(int inside, int at)
    {
        if (working || (inside, at) == (group, row)) return;
        (group, row, sure, forgets, answer, unsaved, why) = (inside, inside == group ? at : 0, false, false, null, null, null);
        View = Build();
    }

    private string[] Now => [.. mods.Where(mod => mod.On).Select(mod => mod.Key)];

    // Null: there is nothing to do yet. A wish to save a set has no name, the player types it.
    public ModWish? Accept()
    {
        if (working) return null;
        if (unsaved is { } waits)
        {
            (unsaved, why, working) = (null, null, true);
            View = Build();
            return waits;
        }
        answer = null;
        ModWish? wish = null;
        if (group == 0)
        {
            if (row < mods.Length && !mods[row].Stays)
            {
                var mod = mods[row];
                wish = new(ModWork.Switch, mod.On ? [.. Now.Where(key => key != mod.Key)] : [.. Now, mod.Key]);
            }
        }
        else if (row == 0) return new(ModWork.Save, Now);
        else if (forgets) wish = new(ModWork.Forget, [], sets[row - 2].Name);
        else
        {
            var set = Chosen;
            if (ModRules.Changes(set, mods) > 0)
                if (sure) wish = new(ModWork.Switch, [.. set.On, .. mods.Where(mod => mod.Stays && mod.On).Select(mod => mod.Key)], set.Name);
                else sure = true;
        }
        if (wish != null) (working, sure, forgets) = (true, false, false);
        View = Build();
        return wish;
    }

    // Asks whether the set should go. A set never takes a mod with it.
    public void Reset()
    {
        if (working || unsaved != null || group == 0 || row < 2) return;
        (forgets, sure, answer) = (true, false, null);
        View = Build();
    }

    // The keyboard was closed, or the name is typed.
    public ModWish? Named(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || working) return null;
        working = true;
        View = Build();
        return new(ModWork.Save, Now, name.Length <= LongestName ? name : name[..LongestName].TrimEnd());
    }

    // A name that is free.
    public string Suggested
    {
        get
        {
            for (int number = sets.Length + 1; ; number++)
                if (Say.It($"Set {number}") is var name && sets.All(set => !set.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return name;
        }
    }

    // False: the page closes.
    public bool Back()
    {
        if (working) return true;
        if (!sure && !forgets && unsaved == null) return false;
        (sure, forgets, unsaved, why) = (false, false, null, null);
        View = Build();
        return true;
    }

    private ModSet Chosen => row == 1 ? new(Say.It("Without mods"), []) : sets[row - 2];

    private SettingsLine[] Lines() => group == 0 ? [.. mods.Select(Line)]
        : [new(Say.It("Save what is on now"), "", Say.It("Keeps under a name which mods are on. Later one press brings them back."), Opens: true), Set(new(Say.It("Without mods"), [])), .. sets.Select(Set)];

    private SettingsLine Line(GameMod mod)
    {
        var loader = mod.Loader switch { ModLoader.BepInEx => "BepInEx", ModLoader.MelonLoader => "MelonLoader", _ => "SMAPI" };
        var about = mod.Version == null ? Say.It($"A mod for {loader}.") : Say.It($"Version {mod.Version}, a mod for {loader}.");
        var state = mod.On ? Say.It("On, stays") : Say.It("Off, stays");
        switch (mod.Trouble)
        {
            case ModTrouble.Twice: return new(mod.Name, Say.It("There twice"), Say.It("It lies in the folder of the game switched on and off at the same time. Sofaro does not know which one is right and leaves both."));
            case ModTrouble.InTheWay: return new(mod.Name, state, Say.It("Something with the same name lies where its files would have to go. Sofaro writes over nothing, so it stays as it is."));
            case ModTrouble.TooMany: return new(mod.Name, state, Say.It("It has more files than Sofaro looks at, so it stays as it is."));
            case ModTrouble.Unreadable: return new(mod.Name, state, Say.It("Its files cannot be read right now, so it stays as it is."));
        }
        if (mod.On && ModRules.Lacks(mod, mods) is { Length: > 0 } lacks) about += " " + Say.It($"It needs {List(lacks)}, and that is off.");
        else if (ModRules.NeededBy(mod, mods) is { Length: > 0 } needed) about += " " + (mod.On ? Say.It($"{List(needed)} needs it.") : Say.It($"{List(needed)} needs it, and it is off."));
        return new(mod.Name, mod.On ? Say.It("On") : Say.It("Off"), about + " " + Say.It("Nothing is deleted when it is off."));
    }

    private SettingsLine Set(ModSet set)
    {
        int changes = ModRules.Changes(set, mods);
        var gone = set.On.Count(key => mods.All(mod => !mod.Key.Equals(key, StringComparison.OrdinalIgnoreCase)));
        var help = set.On.Length == 0 ? Say.It("Switches all of them off. They stay in the folder of the game.") : Say.It($"{set.On.Length} mods are on in this set, all others off.");
        if (gone > 0) help += " " + Say.It($"{gone} of them are not there any more.");
        if (ModRules.Staying(set, mods) is { Length: > 0 } stay) help += " " + Say.It($"Sofaro cannot switch {List(stay)}.");
        return new(set.Name, ModRules.Is(set, mods) ? Say.It("On now") : changes == 0 ? Say.It("Not complete") : Say.It($"{changes} changes"), help, Opens: true);
    }

    private static string List(string[] names) => names.Length <= 3 ? string.Join(", ", names) : Say.It($"{string.Join(", ", names[..3])} and others");

    private SettingsView Build()
    {
        var lines = Lines();
        if (working) lines[row] = lines[row] with { Value = Say.It("Working…") };
        else if (unsaved != null) lines[row] = lines[row] with { Value = Say.It("Without a backup?"), Help = why! };
        else if (forgets) lines[row] = lines[row] with { Value = Say.It("Forget this set?") };
        else if (sure) lines[row] = lines[row] with { Value = Say.It("Press again to do it") };
        else if (answer != null) lines[row] = lines[row] with { Help = answer };
        bool can = group == 1 ? row == 0 || row > 1 && forgets || ModRules.Changes(Chosen, mods) > 0 : row < mods.Length && !mods[row].Stays;
        (HintKey, string)[] hints = working ? [] : unsaved != null || forgets ? [(HintKey.Accept, Say.It("Yes")), (HintKey.Back, Say.It("No"))]
            : [.. can ? new[] { (HintKey.Accept, group == 0 ? mods[row].On ? Say.It("Switch off") : Say.It("Switch on") : row == 0 ? Say.It("Save") : Say.It("Use")) } : [], (HintKey.Back, sure ? Say.It("No") : Say.It("Back")),
                .. group == 1 && row > 1 ? new[] { (HintKey.Reset, Say.It("Forget")) } : [], (HintKey.Section, Say.It("Section"))];
        return new(group, lines, row, settings, false, hints) { Heading = Say.It("Mods"), Back = game, Groups = [Say.It("Mods"), Say.It("Sets")] };
    }
}
