namespace Sofaro.Core;

public enum FolderKind { Empty, Pc, OldGames, OneConsole, TooMuch, Unread }

// What lies in a folder, seen by somebody who may read the disk. Count: games on the PC or consoles, by what it is.
public sealed record FolderLook(string? Folder, (string Name, string Folder)[] Inner, FolderKind Kind = FolderKind.Empty, int Count = 0);

/// <summary>The page "Game folders": folders that the player has chosen, beside those that Sofaro finds by itself. Walks through the drives with a controller.
/// It never changes anything on the disk. Taking a folder off the list hides its games and deletes nothing.</summary>
public sealed class FolderMenu
{
    public const int Most = 8;
    private readonly string back;
    private Settings settings;
    private FolderLook? look; // Null: it is being read.
    private bool walking;
    private string? place, came; // Where the player stands, null for the drives. Came: the folder they were in before, it is selected again.
    private string? asked; // The folder that is about to go.
    private int row;

    public FolderMenu(Settings settings, string back)
    {
        (this.settings, this.back) = (settings, back);
        View = Build();
    }

    public SettingsView View { get; private set; }
    public Settings Settings => settings;

    // What has to be read now. False: nothing. The folder is null for the list of the drives.
    public bool Wants(out string? folder)
    {
        folder = place;
        return walking && look == null;
    }

    public void Take(FolderLook next)
    {
        if (!walking || look != null || next.Folder != place) return;
        look = next;
        row = came != null && Array.FindIndex(next.Inner, one => Same(one.Folder, came)) is >= 0 and var at ? at + Head : 0;
        View = Build();
    }

    private int Head => place == null ? 0 : 1;

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, View.Lines.Length - 1);
        if (next == row) return;
        (row, asked) = (next, null);
        View = Build();
    }

    public void Accept()
    {
        var folders = settings.GameFolders.All;
        if (!walking)
        {
            if (row < folders.Length)
            {
                if (asked == folders[row]) (settings, asked) = (settings with { GameFolders = settings.GameFolders.Without(folders[row]), LeftFolders = new([folders[row], .. settings.LeftFolders.Without(folders[row]).All], OwnFolders.Remembered) }, null);
                else asked = folders[row];
            }
            else if (folders.Length < Most) Go(null, null);
        }
        else if (look == null) return;
        else if (place != null && row == 0)
        {
            if (!Fits) return;
            settings = settings with { GameFolders = settings.GameFolders.With(place), LeftFolders = settings.LeftFolders.Without(place) };
            (walking, look, came) = (false, null, null);
            row = Array.FindIndex(settings.GameFolders.All, one => Same(one, place));
        }
        else if (row - Head < look.Inner.Length) Go(look.Inner[row - Head].Folder, null);
        row = Math.Max(0, row);
        View = Build();
    }

    // False: the page closes.
    public bool Back()
    {
        if (asked != null) asked = null;
        else if (!walking) return false;
        else if (place == null) (walking, look, row) = (false, null, settings.GameFolders.All.Length);
        else Go(Path.GetDirectoryName(place), place);
        View = Build();
        return true;
    }

    private void Go(string? to, string? from) => (walking, look, place, came, row) = (true, null, to, from, 0);
    private bool Fits => look is { Kind: FolderKind.Pc or FolderKind.OldGames } && !settings.GameFolders.All.Any(one => Same(one, place!));
    private static bool Same(string one, string other) => string.Equals(Path.TrimEndingDirectorySeparator(one), Path.TrimEndingDirectorySeparator(other), StringComparison.OrdinalIgnoreCase);

    // A whole path has no room in a row.
    private static string Short(string folder) => Path.GetFileName(folder) is { Length: > 0 } name ? name : folder;

    private SettingsLine Here() => look == null ? new(Say.It("One moment…"), "", "") : settings.GameFolders.All.Any(one => Same(one, place!)) ? new(Say.It("Take this folder"), Say.It("Taken already"), Say.It("Its games are in your library."))
        : look.Kind switch
        {
            FolderKind.Pc => new(Say.It("Take this folder"), Say.It($"{look.Count} folders"), Say.It("PC games: every folder in it counts as one game."), Opens: true),
            FolderKind.OldGames => new(Say.It("Take this folder"), Say.It($"{look.Count} consoles"), Say.It("Old games: one folder for each console lies in it."), Opens: true),
            FolderKind.OneConsole => new(Say.It("Take this folder"), Say.It("Not this one"), Say.It("This is the folder of one console. Go back one step and take the folder around it.")),
            FolderKind.TooMuch => new(Say.It("Take this folder"), Say.It("Not this one"), Say.It("Far more than games lies here. Choose the folder with the games inside of it.")),
            FolderKind.Unread => new(Say.It("Take this folder"), Say.It("Not this one"), Say.It("Windows does not let Sofaro read it.")),
            _ => new(Say.It("Take this folder"), Say.It("Not this one"), Say.It("There are no folders in it, and every game needs one of its own."))
        };

    private SettingsView Build()
    {
        var folders = settings.GameFolders.All;
        SettingsLine[] lines = !walking
            ? [.. folders.Select(one => asked == one
                    ? new SettingsLine(Short(one), Say.It("Press again"), Say.It("Its games leave your library. Nothing is deleted on the disk, and hours and saves stay."), Opens: true)
                    : new(Short(one), "", one + "\n" + Say.It("Select it to take it off the list."), Opens: true)),
                folders.Length < Most ? new(Say.It("Add a folder"), "", Say.It("With PC games, or with old games in one folder for each console. Folders called \"Games\" or \"Emulation\" are found without your help."), Opens: true)
                    : new(Say.It("Add a folder"), Say.It($"{Most} at most"), Say.It("Take one off the list first."))]
            : [.. place == null ? look == null ? [Here()] : Array.Empty<SettingsLine>() : [Here()],
                .. (look?.Inner ?? []).Select(one => new SettingsLine(one.Name, "", place == null ? Say.It("Opens the drive.") : Say.It("Opens the folder."), Opens: true)) is var inner && look != null && place == null && look.Inner.Length == 0
                    ? [new SettingsLine(Say.It("No drive can be read"), "", "")] : inner];
        row = Math.Clamp(row, 0, lines.Length - 1);
        return new(0, lines, row, settings, false, [(HintKey.Accept, walking && row == 0 && place != null ? "Take" : asked != null ? "Take off" : "Open"), (HintKey.Back, "Back")])
            { Groups = [walking && place != null ? Short(place) : Say.It("Folders")], Heading = walking ? Say.It("Choose a folder") : Say.It("Game folders"), Back = !walking ? back : place == null ? Say.It("Game folders") : Path.GetDirectoryName(place) is { } above ? Short(above) : Say.It("Drives") };
    }
}

/// <summary>Folders with games that the player has chosen, or taken off again: of those far more are remembered. Compares by its content, as the settings need it.</summary>
public sealed class OwnFolders(IEnumerable<string> folders, int most = FolderMenu.Most) : IEquatable<OwnFolders>
{
    public const int Remembered = 200;
    public static readonly OwnFolders None = new([]);
    public string[] All { get; } = [.. folders.Where(one => one.Length > 3 && Path.IsPathFullyQualified(one)).Select(one => Path.TrimEndingDirectorySeparator(one)).Distinct(StringComparer.OrdinalIgnoreCase).Take(most)];
    public OwnFolders With(string folder) => new([.. All, folder], most);
    public OwnFolders Without(string folder) => new(All.Where(one => !one.Equals(folder, StringComparison.OrdinalIgnoreCase)), most);
    public bool Equals(OwnFolders? other) => other != null && All.SequenceEqual(other.All, StringComparer.OrdinalIgnoreCase);
    public override bool Equals(object? other) => Equals(other as OwnFolders);
    public override int GetHashCode() => All.Length == 0 ? 0 : HashCode.Combine(All.Length, StringComparer.OrdinalIgnoreCase.GetHashCode(All[0]));
}
