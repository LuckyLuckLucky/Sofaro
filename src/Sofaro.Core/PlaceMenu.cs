namespace Sofaro.Core;

public enum PlacePart { Consoles, Lists, Genres }

// The consoles, lists and genres above the row as a list to choose from, with the number of their games. For a library with many
// consoles: the shoulder buttons go through them one by one.
public sealed class PlaceMenu
{
    private readonly Settings settings; // The screen of the settings paints this too.
    private int group, row;

    public GamePlace Place { get; private set; }
    public SettingsView View { get; private set; }

    public PlaceMenu(GamePlace place, Settings settings)
    {
        (Place, this.settings) = (place, settings);
        row = place.Console;
        View = Build();
    }

    // Where A leads: the place of the row in GamePlace.
    public (PlacePart Part, int At) Chosen => ((PlacePart)group, row);

    // Without a known genre there are only two parts: the texts of the games come later, or never.
    private string[] Groups => Place.Genres.Length > 0 ? ["Consoles", "Lists", "Genres"] : ["Consoles", "Lists"];
    private static (string Name, int Count)[] RowsOf(GamePlace place, int group) => group switch { 0 => place.Consoles, 1 => place.Lists, _ => place.Genres };
    private (string Name, int Count)[] Rows => RowsOf(Place, group);

    public void Move(int step) => Select(group, row + step);

    public void Section(int step)
    {
        int next = Math.Clamp(group + step, 0, Groups.Length - 1);
        if (next != group) Select(next, next switch { 0 => Place.Console, 1 => Place.List, _ => Place.Genre });
    }

    // The library or the hours changed meanwhile. The selection stays on its row. Two lists can have the same name.
    public void Update(GamePlace next)
    {
        if (ReferenceEquals(next, Place)) return;
        if (group == 2 && next.Genres.Length == 0) (group, row) = (0, Place.Console);
        int at = group == 1 ? Array.IndexOf(next.Keys, Place.Keys[row]) : Array.FindIndex(RowsOf(next, group), one => one.Name == Rows[row].Name);
        Place = next;
        row = Math.Clamp(at < 0 ? row : at, 0, Rows.Length - 1);
        View = Build();
    }

    private void Select(int inside, int at)
    {
        int length = RowsOf(Place, inside).Length;
        at = Math.Clamp(at, 0, length - 1);
        if ((inside, at) == (group, row)) return;
        (group, row) = (inside, at);
        View = Build();
    }

    private SettingsView Build() => new(group, [.. Rows.Select(one => new SettingsLine(one.Name, one.Count == 1 ? "1 game" : $"{one.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} games", ""))], row, settings, false,
        [(HintKey.Accept, "Open"), (HintKey.Back, "Back"), (HintKey.Section, "Section")])
        { Heading = "Consoles and lists", Groups = Groups };
}
