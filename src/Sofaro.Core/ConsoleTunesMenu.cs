namespace Sofaro.Core;

/// <summary>The page "Music of the consoles". First the consoles, and behind each one everything that can be chosen for it. Painted like the settings.
/// The row that is selected is heard, see Heard.</summary>
public sealed class ConsoleTunesMenu
{
    private readonly string[] consoles;
    private readonly Func<string, string?> folder; // The folder with the name of a console, when there is music in it.
    private Settings settings;
    private MusicFiles? files; // Null: the folder was not read yet.
    private (string Name, string Where, string? Choice)[] choices = []; // Made once for each console and each folder: it can be thousands, and Heard is asked in every picture.
    private string? open; // The console whose choices are seen.
    private int row, stood;

    private static readonly string[] Pieces = [.. Enum.GetValues<Tune>().Where(one => one != Tune.Mine).Select(one => one.ToString())];

    public SettingsView View { get; private set; }

    public ConsoleTunesMenu(Settings settings, string[] consoles, MusicFiles? files, Func<string, string?> folder)
    {
        (this.settings, this.consoles, this.files, this.folder) = (settings, consoles, files, folder);
        choices = Choices();
        View = Build();
    }

    public Settings Settings => settings;

    // The console of the row, and what is tried for it. Without a console: what is heard everywhere.
    public (string? Console, string? Choice) Heard => open != null ? (open, choices[row].Choice) : row == 0 ? (null, null) : (consoles[row - 1], settings.ConsoleMusic.Of(consoles[row - 1]));

    // The player has copied files and came back.
    public void Take(MusicFiles? next)
    {
        if (ReferenceEquals(next, files)) return;
        var before = open == null ? null : choices[row].Choice;
        files = next;
        choices = Choices();
        if (open != null) row = Math.Max(0, Array.FindIndex(choices, one => one.Choice == before));
        View = Build();
    }

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, View.Lines.Length - 1);
        if (next == row) return;
        row = next;
        View = Build();
    }

    // True: the player wants to see the folder.
    public bool Accept()
    {
        if (open == null)
        {
            if (row == 0) return true;
            (stood, open) = (row, consoles[row - 1]);
            row = Math.Max(0, Array.FindIndex(choices, one => one.Choice == settings.ConsoleMusic.Of(open)));
        }
        else
        {
            settings = settings with { ConsoleMusic = settings.ConsoleMusic.With(open, choices[row].Choice) };
            (row, open) = (stood, null);
        }
        View = Build();
        return false;
    }

    // False: the page closes.
    public bool Back()
    {
        if (open == null) return false;
        (row, open) = (stood, null);
        View = Build();
        return true;
    }

    private (string Name, string Where, string? Choice)[] Choices() =>
    [
        (Say.It("Nothing of its own"), "", null),
        .. Pieces.Select(piece => (piece, "Sofaro", (string?)piece)),
        .. (files ?? MusicFiles.None).Folders.OrderBy(one => one.Key, StringComparer.OrdinalIgnoreCase).SelectMany(one => one.Value.Select(file => (Path.GetFileNameWithoutExtension(file), one.Key, (string?)files!.Name(file))))
    ];

    private string Value(string console) => settings.ConsoleMusic.Of(console) is { } choice ? Pieces.Contains(choice) ? choice : files == null || files.File(choice) != null ? Path.GetFileNameWithoutExtension(choice) : Say.It("The file is gone")
        : folder(console) is { } own ? Say.It($"Folder {own}") : "";

    private SettingsView Build()
    {
        var off = settings.Music == Loudness.Off ? Say.It(" Music is off in the settings, so nothing is heard now.") : "";
        SettingsLine[] lines = open == null
            ? [new(Say.It("Open the folder for music"), "", Say.It("Shows it in Windows. Copy MP3, OGG or WAV files into it and come back, then you can choose them here. A folder in it with the name of a console is found by itself.") + off, Opens: true),
                .. consoles.Select(console => new SettingsLine(Consoles.Shown(console), Value(console), Say.It("Heard while this console is chosen. Without music of its own, what is heard everywhere simply goes on.") + off, Opens: true))]
            : [.. choices.Select(one => new SettingsLine(one.Name, one.Where, one.Choice == null ? Say.It("What is heard everywhere goes on, or the music in the folder of this console.") + off
                : Say.It($"You hear it now. Select it for {Consoles.Shown(open)}.") + off))];
        row = Math.Clamp(row, 0, lines.Length - 1);
        return new(0, lines, row, settings, false, [(HintKey.Accept, open == null ? "Open" : "Choose"), (HintKey.Back, "Back")])
            { Groups = [Say.It("Your consoles")], Heading = open != null ? Consoles.Shown(open) : Say.It("Music of the consoles"), Back = open == null ? "Settings" : Say.It("Music of the consoles") };
    }
}
