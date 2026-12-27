namespace Sofaro.Core;

// What the shell has to do. Code: the code is asked for, and then the profile is changed.
public enum ProfileOrder { None, Switch, Code, NewName, Rename, NewCode }

/// <summary>The page "Profiles": who plays, their age limits, and the code that leads out of a profile with one. Painted like the settings.</summary>
public sealed class ProfilesMenu
{
    private readonly Settings settings;
    private readonly Profiles profiles;
    private int row;
    private bool sure;
    private string? said; // About the row that is selected.

    public SettingsView View { get; private set; }

    public ProfilesMenu(Settings settings, Profiles profiles)
    {
        (this.settings, this.profiles) = (settings, profiles);
        row = Array.IndexOf(profiles.All, profiles.Active);
        View = Build();
    }

    // In a profile with a limit there is only the way out of it.
    private bool Locked => profiles.Active.Limited;
    private int Count => profiles.All.Length;
    private PlayerProfile? Selected => row < Count ? profiles.All[row] : null;
    private int NewRow => !Locked && Count < Profiles.Most ? Count : -1;
    private int CodeRow => Locked ? -1 : NewRow < 0 ? Count : Count + 1;
    private int Rows => Locked ? Count : CodeRow + 1;

    public static string Name(PlayerProfile one) => one.Name != "" ? one.Name : Say.It("Me");
    private static string Until(int age) => age == 0 ? Say.It("All games") : Say.It($"Up to {age} years");

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, Rows - 1);
        if (next == row) return;
        (row, sure, said) = (next, false, null);
        View = Build();
    }

    // The age limit.
    public void Change(int step)
    {
        if (Locked || Selected is not { } one || one.Id == "") return;
        int now = Array.IndexOf(Profiles.Ages, one.MaxAge), next = Math.Clamp(now + step, 0, Profiles.Ages.Length - 1);
        if (next == now) return;
        sure = false;
        said = one.Id == profiles.Active.Id && next > 0 ? Say.It("Change to another profile first. Its games are on the screen right now.") : !profiles.HasCode && next > 0 ? Say.It("First choose a code, in the last row. Without one nobody would be kept in this profile.") : profiles.Limit(one.Id, Profiles.Ages[next]) ? null : NotSaved;
        View = Build();
    }

    public (ProfileOrder Order, string Id) Accept()
    {
        if (sure && Selected is { } gone)
        {
            sure = false;
            said = profiles.Remove(gone.Id) ? null : NotSaved;
            row = Math.Min(row, Rows - 1);
            View = Build();
            return default;
        }
        said = null;
        if (row == NewRow) return (ProfileOrder.NewName, "");
        if (row == CodeRow) return (ProfileOrder.NewCode, "");
        if (Selected is not { } one) return default;
        if (one.Id == profiles.Active.Id) return Locked ? default : (ProfileOrder.Rename, one.Id);
        return (profiles.NeedsCode(one.Id) ? ProfileOrder.Code : ProfileOrder.Switch, one.Id);
    }

    // Asks first. The one that is open and the first one stay.
    public void Remove()
    {
        if (Locked || Selected is not { } one || one.Id == "" || one.Id == profiles.Active.Id) return;
        (sure, said) = (true, null);
        View = Build();
    }

    // False: the page closes.
    public bool Back()
    {
        if (!sure) return false;
        sure = false;
        View = Build();
        return true;
    }

    private static string NotSaved => Say.It("This could not be saved. Try it again.");
    public void Failed() => Tell(NotSaved);
    public void WrongCode() => Tell(Say.It("That is not the code."));
    public void BadCode() => Tell(Say.It($"A code has {Profiles.ShortestCode} to {Profiles.LongestCode} letters or numbers."));

    private void Tell(string text)
    {
        said = text;
        View = Build();
    }

    // After a change from the keyboard.
    public void Update(string? select = null)
    {
        if (select != null && Array.FindIndex(profiles.All, one => one.Id == select) is >= 0 and var at) row = at;
        row = Math.Clamp(row, 0, Rows - 1);
        said = null;
        View = Build();
    }

    private SettingsLine Line(PlayerProfile one, int at)
    {
        bool open = one.Id == profiles.Active.Id, changes = !Locked && one.Id != "";
        int age = Array.IndexOf(Profiles.Ages, one.MaxAge);
        var help = at == row && said != null ? said : at == row && sure ? Say.It("Its favourites and hours are not shown any more. Games and saves stay.")
            : one.Id == "" ? Say.It("Everything from before the profiles belongs here. This profile always sees all games.")
            : one.Limited ? Say.It($"Only games up to {one.MaxAge} years, by their rating. A game that nobody has rated is not shown, unless you allow it in its options. Ratings come from IGDB, with a key of your own. No settings of the library, no apps. To leave it, the code is needed.")
            : Say.It("Favourites and hours of its own. Games, saves and settings are the same for all.");
        return new(Name(one), sure && at == row ? Say.It("Remove it?") : (open ? Say.It("Here now") + " · " : "") + Until(one.MaxAge), help, Less: changes && age > 0, More: changes && !open && age < Profiles.Ages.Length - 1, Opens: !open || !Locked);
    }

    private SettingsView Build()
    {
        List<SettingsLine> lines = [.. profiles.All.Select(Line)];
        if (NewRow >= 0) lines.Add(new(Say.It("New profile"), "", row == NewRow && said != null ? said : Say.It("For somebody else who plays here."), Opens: true));
        if (CodeRow >= 0) lines.Add(new(Say.It("Code"), profiles.HasCode ? Say.It("There") : Say.It("None yet"), row == CodeRow && said != null ? said
            : Say.It($"Leads out of a profile with an age limit. When it is forgotten: put a file named {Profiles.Forgotten} into the data folder and start Sofaro again. This keeps a child in Sofaro, and is no lock for Windows."), Opens: true));
        (HintKey, string)[] hints = sure ? [(HintKey.Accept, Say.It("Yes, remove")), (HintKey.Back, Say.It("No"))] : [
            .. Selected is not { } one ? [(HintKey.Accept, Say.It("Type"))] : one.Id != profiles.Active.Id ? [(HintKey.Accept, Say.It("Change to it"))] : Locked ? [] : new[] { (HintKey.Accept, Say.It("Rename")) },
            .. !Locked && Selected is { Id: not "" } shut && shut.Id != profiles.Active.Id ? [(HintKey.Change, Say.It("Age"))] : Array.Empty<(HintKey, string)>(),
            .. !Locked && Selected is { Id: not "" } other && other.Id != profiles.Active.Id ? [(HintKey.Reset, Say.It("Remove"))] : Array.Empty<(HintKey, string)>(),
            (HintKey.Back, Say.It("Back"))];
        if (profiles.Broken) (lines, hints) = ([new(Say.It("Cannot be read"), "", Say.It("The file profiles.json is damaged or from a newer Sofaro. It stays as it is, and all games are shown."))], [(HintKey.Back, Say.It("Back"))]);
        return new(0, [.. lines], Math.Min(row, lines.Count - 1), settings, false, hints) { Heading = Say.It("Profiles"), Back = "Settings", Groups = [Say.It("Who plays")] };
    }
}
