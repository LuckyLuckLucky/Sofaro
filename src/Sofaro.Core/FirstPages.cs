using System.Globalization;

namespace Sofaro.Core;

// Where a new player is. The names stand in the settings file. None: nobody has decided yet, for example in a profile from an older Sofaro.
// Ask: the file with the settings was lost, only the question about the internet. Import: the last page until task 120.
public enum FirstPage { None, Hello, Picture, Games, Consoles, Internet, Models, Sound, Players, Ready, Done, Ask, Import, Start }

// Who plays here. More than one: the page of the profiles opens after the setup.
public enum PlayersHere { One, Several, Children }

/// <summary>The setup for somebody who has never seen Sofaro: ten quiet steps, painted like the main menu. The search for games runs behind them. Until
/// the player has said yes, nothing leaves this PC. Every step can be skipped, and "Go on" is always chosen already.</summary>
public sealed class FirstPages
{
    private static readonly FirstPage[] Steps = [FirstPage.Hello, FirstPage.Picture, FirstPage.Games, FirstPage.Consoles, FirstPage.Internet, FirstPage.Models, FirstPage.Sound, FirstPage.Start, FirstPage.Players, FirstPage.Ready];
    private static readonly string[] Names = ["Welcome", "Picture", "Games", "Consoles", "Internet", "Models", "Sound", "Start", "Players", "Ready"];

    // What a row does. Next goes on. A row with Change has values, and A takes the next one.
    private sealed record Row(SettingsLine Line, Action? Does = null, Action<int>? Change = null, bool Next = false);

    // Again: opened from the settings. Then nothing is saved about the pages, and Back leaves on the first one.
    private readonly bool again;
    private FirstPage page;
    private Row[] rows = [];
    private int row;
    private LibraryInfo info = LibraryInfo.None with { Searching = true };
    private int games;
    private bool playnite, skipped;
    private (int Ready, int All)? consoles;
    private string[] waiting = []; // Emulators that Sofaro can set up and has not.
    private bool working, sure;
    private string? told; // How it went.

    public Settings Settings { get; private set; }
    public SettingsView View { get; private set; }

    /// <summary>The pages are over.</summary>
    public bool Over => page == FirstPage.Done;

    /// <summary>And the player wants the import from Lumen next.</summary>
    public bool Imports => Over && !skipped && playnite && Settings.OfferImport;
    public PlayersHere Players { get; private set; }

    public Action? Search { get; init; }
    public Action? OpenModels { get; init; }
    public Action? OpenFolders { get; init; }
    /// <summary>Sets up all emulators that wait for it. The player has said yes twice.</summary>
    public Action? SetUpEmulators { get; init; }
    public Action? WatchIntro { get; init; }

    // The player comes back from the page of the folders.
    public void Use(Settings next)
    {
        Settings = next;
        rows = Rows();
        row = Math.Min(row, rows.Length - 1);
        View = Build();
    }

    /// <summary>What the settings have to be before the first picture. Fresh: there was no file with settings. Empty: no game is known and the
    /// library can be saved. With games the file is lost, or nobody has ever changed a setting. Nobody knows then what the player has said about
    /// the internet, so that one question is asked, and Sofaro stays offline until it is answered.</summary>
    public static Settings Begin(Settings settings, bool fresh, bool empty) =>
        settings.First != FirstPage.None || !fresh ? settings : settings with { First = empty ? FirstPage.Hello : FirstPage.Ask, LookUpGames = false };

    public static bool Wanted(Settings settings) => settings.First is not (FirstPage.None or FirstPage.Done);

    public FirstPages(Settings settings, bool again = false)
    {
        (Settings, this.again) = (settings, again);
        page = again || !Wanted(settings) ? FirstPage.Hello : settings.First switch
        {
            FirstPage.Import => FirstPage.Games,
            FirstPage.Ready => FirstPage.Players, // Who plays stands in no file, so it is asked again.
            _ => settings.First
        };
        View = Turn();
    }

    // Playnite: it has a library here. Games: how many are found so far. Consoles: how many have an emulator, null while nobody knows.
    public void Update(LibraryInfo next, int found, bool hasPlaynite, (int Ready, int All)? ready = null)
    {
        if (next.Searching == info.Searching && next.Sources.SequenceEqual(info.Sources) && next.Problems.SequenceEqual(info.Problems) && found == games && hasPlaynite == playnite && ready == consoles) return;
        (info, games, playnite, consoles) = (next, found, hasPlaynite, ready);
        Again();
    }

    /// <summary>What can be set up, whether that goes on just now, and how it went: empty when all is well, null before.</summary>
    public void Emulators(string[] names, bool works, string? went)
    {
        if (names.SequenceEqual(waiting) && works == working && went == told) return;
        (waiting, working, told) = (names, works, went);
        Again();
    }

    private void Again()
    {
        // The selection stays on its row when others come before it.
        var stood = rows[row].Line.Name;
        rows = Rows();
        row = Array.FindIndex(rows, one => one.Line.Name == stood) is >= 0 and var at ? at : Math.Min(row, rows.Length - 1);
        View = Build();
    }

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, rows.Length - 1);
        if (next == row) return;
        row = next;
        if (sure)
        {
            sure = false;
            rows = Rows();
        }
        View = Build();
    }

    public void Change(int step) => Do(rows[row].Change is { } change ? () => change(step) : null);

    public void Accept()
    {
        if (Over) return;
        var now = rows[row];
        if (now.Next) Go(1);
        else Do(now.Does ?? (now.Change is { } change ? () => change(0) : null));
    }

    // The step stays as it is. Without an answer about the internet Sofaro stays offline.
    public void Skip()
    {
        if (page is FirstPage.Hello or FirstPage.Ready or FirstPage.Done) return;
        if (page is FirstPage.Internet or FirstPage.Ask && !(again || Settings.InternetAnswered)) Settings = Settings with { LookUpGames = false, InternetAnswered = true };
        Go(1);
    }

    // On the first page there is nothing behind it, unless it was opened from the settings.
    public void Back()
    {
        if (page is FirstPage.Ask or FirstPage.Done) return;
        if (page != FirstPage.Hello) Go(-1);
        else if (again)
        {
            // That is no end of the setup, so nothing opens after it.
            skipped = true;
            Players = PlayersHere.One;
            To(FirstPage.Done);
        }
    }

    private void Do(Action? what)
    {
        if (what == null) return;
        var before = page;
        what();
        if (page != before) return;
        rows = Rows();
        row = Math.Min(row, rows.Length - 1);
        View = Build();
    }

    private void Go(int step) => To(page == FirstPage.Ask ? FirstPage.Done : Array.IndexOf(Steps, page) + step is var at && at < Steps.Length ? Steps[at] : FirstPage.Done);

    private void To(FirstPage next)
    {
        page = next;
        sure = false;
        if (!again) Settings = Settings with { First = next };
        View = Turn();
    }

    // A new page. What leads on is chosen, or the answer from before.
    private SettingsView Turn()
    {
        rows = Rows();
        row = page switch
        {
            FirstPage.Internet or FirstPage.Ask => (again || Settings.InternetAnswered) && !Settings.LookUpGames ? 1 : 0,
            FirstPage.Players => (int)Players,
            _ => Math.Max(0, Array.FindIndex(rows, one => one.Next))
        };
        return Build();
    }

    private static readonly string[] Switch = ["Off", "On"];
    private static Row GoOn(string value = "", string help = "") => new(new("Go on", value, help, Opens: true), Next: true);

    // Step 0: A was pressed, that takes the next value and starts again after the last one.
    private Row Values(string name, string help, string[] values, int index, Func<int, Settings> with, SettingsPreview preview = SettingsPreview.None) =>
        new(new(name, values[index], help, preview, index > 0, index < values.Length - 1),
            Change: step => Settings = with(step == 0 ? (index + 1) % values.Length : Math.Clamp(index + step, 0, values.Length - 1)));

    private Row[] Folder() => OpenFolders == null ? [] : [new(new(Say.It("Add a folder"), Settings.GameFolders.All.Length is > 0 and var own ? $"{own}" : "", Say.It("Your games lie somewhere else? Show Sofaro the folder."), Opens: true), () => OpenFolders())];

    // A new emulator often knows no controller, and asks things that need a mouse. That is seen only when a game stands still, so it is offered here.
    private Row[] SetUp()
    {
        var name = Say.It("Set up the emulators");
        if (working) return [new(new(name, Say.It("Working…"), ""))];
        if (waiting.Length > 0 && SetUpEmulators != null)
            return [new(new(name, sure ? Say.It("Press again to do it") : waiting.Length == 1 ? Say.It("1 is not set up") : Say.It($"{waiting.Length} are not set up"),
                (string.IsNullOrEmpty(told) ? "" : told + " ") + string.Join(", ", waiting) + ". " + Say.It("Most of them know your controller then, ask nothing and show a sharper picture. Their settings are copied first, and you can take it back: Settings, Library, Emulators."), Opens: true), () =>
                {
                    if (sure) SetUpEmulators();
                    sure = !sure;
                })];
        return told == null ? [] : [new(new(name, told == "" ? Say.It("Done") : Say.It("Not all of them"), told))];
    }

    private Row[] Rows() => page switch
    {
        FirstPage.Hello =>
        [
            new(new("Set up Sofaro", "", "A few short steps, about two minutes. Your games are being searched for already.", Opens: true), Next: true),
            new(new("Start right away", "", again ? "Back to the settings." : "Sofaro takes good defaults and stays offline. You find these pages again in the settings, under About.", Opens: true), Leave)
        ],
        FirstPage.Picture =>
        [
            Values("Text size", "Choose what you can read well from where you sit.", [.. SettingsValues.TextSizes.Select(size => size.Name)],
                Math.Max(0, Array.FindIndex(SettingsValues.TextSizes, size => size.Factor == Settings.TextFactor)), i => Settings with { TextFactor = SettingsValues.TextSizes[i].Factor }, SettingsPreview.TextSize),
            Values("High contrast", "White text on dark ground, also over covers.", Switch, Settings.HighContrast ? 1 : 0, i => Settings with { HighContrast = i == 1 }),
            Values("Size of the picture", "Smaller, when the edge of your television cuts something off.", [.. SettingsValues.PictureSizes.Select(percent => $"{percent} %")],
                Math.Max(0, Array.IndexOf(SettingsValues.PictureSizes, (int)MathF.Round(Settings.PictureSize * 100))), i => Settings with { PictureSize = SettingsValues.PictureSizes[i] / 100f }),
            Values("Reduced motion", "Covers and screens change at once instead of sliding.", Switch, Settings.ReducedMotion ? 1 : 0, i => Settings with { ReducedMotion = i == 1 }),
            GoOn("", "Everything on these pages can be changed later in the settings.")
        ],
        FirstPage.Games when Nothing =>
        [
            GoOn("", "You can go on without games. Sofaro looks again at every start."),
            .. Folder(),
            new(new("Search again", "", "After you have copied or installed something.", Opens: true), () => Search?.Invoke()),
            .. info.Problems.Select(one => new Row(new(one.Name, "Problem", one.Problem))),
            new(new("PC games", "Games", "Each game in a folder of its own, inside of a folder called \"Games\". It belongs directly on a drive of this PC, for example C:\\Games.")),
            new(new("Console games", "Emulation", "One folder for each console, inside of a folder called \"Emulation\" or \"ROMs\". The emulators belong into one called \"Emulators\".")),
            new(new("Steam, Epic and GOG", "", "What these launchers have installed is found without your help."))
        ],
        FirstPage.Games =>
        [
            .. info.Sources.Where(source => source.Name != Emulated && source.Value != "0 games").Select(source => Launcher.Of(source.Name) is { } launcher && !Problem(source.Name, out _)
                ? new Row(new(source.Name, Settings.Hides(launcher) ? "Hidden" : source.Value, Settings.Hides(launcher) ? "Its games are not shown. Nothing is changed in the launcher." : "Shown in your library. Switch it off when you do not want to see these games.",
                    Less: Settings.Hides(launcher), More: !Settings.Hides(launcher)), Change: _ => Settings = Settings with { HiddenLaunchers = Settings.HiddenLaunchers ^ launcher })
                : new Row(new(source.Name, source.Value, Problem(source.Name, out var what) ? what : "Found in the folders of your drives."))),
            .. playnite ? [Values("Lumen and Playnite", "Hours, covers, texts, lists and hidden games. After the setup you see first what would happen, and nothing is changed there.", ["Not now", "Bring over"],
                Settings.OfferImport ? 1 : 0, i => Settings with { OfferImport = i == 1 })] : Array.Empty<Row>(),
            .. Folder(),
            GoOn(info.Searching ? "Searching…" : "", info.Searching ? $"{Count} so far. Sofaro goes on looking while you go on." : $"{Count}. More of them can come at any time.")
        ],
        FirstPage.Consoles =>
        [
            new(new("Games", info.Sources.FirstOrDefault(source => source.Name == Emulated).Value is { } many && many != "0 games" ? many : info.Searching ? "Searching…" : "None yet",
                Problem(Emulated, out var problem) ? problem : "One folder for each console, inside of a folder called \"Emulation\" or \"ROMs\", directly on a drive of this PC.")),
            .. Folder(),
            new(new("Emulators", consoles is { All: > 0 } known ? $"{known.Ready} of {known.All} consoles ready" : "", "They belong into a folder called \"Emulators\". One that is missing can be loaded from its makers later: Settings, Library, Emulators.")),
            .. SetUp(),
            new(new("Search again", info.Searching ? "Searching…" : "", "After you have copied something.", Opens: true), () => Search?.Invoke()),
            GoOn("", waiting.Length > 0 && !working ? Say.It("In some of them your controller may do nothing yet. \"Set up the emulators\" changes that, also later: Settings, Library, Emulators.") : "No old games? Then simply go on.")
        ],
        FirstPage.Internet or FirstPage.Ask =>
        [
            new(new("Look up games on the internet", "", SettingsMenu.WhoSees + " Trailers come from Steam or YouTube when you open one.", Opens: true), () => Answer(true)),
            new(new("Stay offline", "", "Nothing leaves this PC. Your games then have drawn covers and no texts.", Opens: true), () => Answer(false))
        ],
        FirstPage.Models =>
        [
            Values("Models", "What stands there when you choose a console. \"My own first\" shows yours, and Sofaro fills the gaps.", SettingsMenu.ModelChoices, Settings.OwnModels ? 1 : 0, i => Settings with { OwnModels = i == 1 }),
            new(new("Open the folder for models", "", "Shows it in Windows. GLB, STL and 3MF files belong there, named after the console.", Opens: true), () => OpenModels?.Invoke()),
            GoOn("", "Sofaro brings 62 consoles along.")
        ],
        FirstPage.Sound =>
        [
            Values("Music", "You hear it while you choose, never during a game. Each console can have its own: Settings, Sound.", ["Orbit", "Night", "Sunday", "My own files", "No music"], Settings.Music == Loudness.Off ? 4 : (int)Settings.Tune,
                i => i == 4 ? Settings with { Music = Loudness.Off } : Settings with { Tune = (Tune)i, Music = Settings.Music == Loudness.Off ? Loudness.Quiet : Settings.Music }),
            .. Settings.Music == Loudness.Off ? Array.Empty<Row>() : [Values("Loudness of the music", "", ["Quiet", "Normal"], Settings.Music == Loudness.Normal ? 1 : 0, i => Settings with { Music = i == 1 ? Loudness.Normal : Loudness.Quiet })],
            Values("Sounds of the buttons", "Soft sounds for moving, choosing and going back.", Enum.GetNames<Loudness>(), (int)Settings.Sounds, i => Settings with { Sounds = (Loudness)i }),
            GoOn("", "Everything is silent as soon as a game starts.")
        ],
        FirstPage.Start =>
        [
            Values("Start animation", SettingsMenu.IntroHelpFor(Settings), Intros.Names, (int)Settings.Intro, i => Settings with { Intro = (Intro)i }, SettingsPreview.Intro),
            .. Settings.Intro == Intro.Off || WatchIntro == null ? Array.Empty<Row>() : [new(new("Watch it", "", SettingsMenu.WatchHelp(Settings), SettingsPreview.Intro, Opens: true), () => WatchIntro())],
            new(new("Go on", "", "You can change it at any time: Settings, Display.", SettingsPreview.Intro, Opens: true), Next: true)
        ],
        FirstPage.Players =>
        [
            new(new("Only me", "", "One library and one set of hours.", Opens: true), () => Play(PlayersHere.One)),
            new(new("Several people", "", "Everybody gets their own favourites and hours. After the setup you make a profile for each one.", Opens: true), () => Play(PlayersHere.Several)),
            new(new("Children too", "", "A profile with an age limit for each child, and a code that leads out of it. You make them after the setup.", Opens: true), () => Play(PlayersHere.Children))
        ],
        _ =>
        [
            new(new("Start playing", "", After, Opens: true), Next: true),
            Told("Text", SettingsValues.TextSizes.FirstOrDefault(size => size.Factor == Settings.TextFactor).Name ?? "", FirstPage.Picture),
            Told("Games", info.Searching ? "Searching…" : Count, FirstPage.Games),
            Told("Internet", Settings.LookUpGames ? "Covers and texts" : "Offline", FirstPage.Internet),
            Told("Models", SettingsMenu.ModelChoices[Settings.OwnModels ? 1 : 0], FirstPage.Models),
            Told("Music", Settings.Music == Loudness.Off ? "No music" : Settings.Tune == Tune.Mine ? "My own files" : Settings.Tune.ToString(), FirstPage.Sound),
            Told("Start animation", Settings.Intro.Name(), FirstPage.Start),
            Told("Players", Players switch { PlayersHere.One => "Only me", PlayersHere.Several => "Several people", _ => "Children too" }, FirstPage.Players)
        ]
    };

    private const string Emulated = "Emulated games";
    // What the search has found counts, not only the lists: those come a moment later, and a launcher can be hidden.
    private bool Nothing => !info.Searching && games == 0 && info.Sources.All(source => source.Value == "0 games" || Problem(source.Name, out _));
    private string Count => games == 1 ? "1 game" : $"{games.ToString("N0", CultureInfo.InvariantCulture)} games";
    private string After => (playnite && Settings.OfferImport, Players) switch
    {
        (true, PlayersHere.One) => "Next Sofaro shows what would come over from Lumen.",
        (true, _) => "Next Sofaro shows what would come over from Lumen, and then you make the profiles.",
        (false, PlayersHere.One) => "You find all of this again in the settings.",
        _ => "Next you make the profiles."
    };

    private Row Told(string name, string value, FirstPage where) => new(new(name, value, "Back to this step.", Opens: true), () => To(where));

    private bool Problem(string source, out string text)
    {
        text = info.Problems.FirstOrDefault(one => one.Name == source).Problem ?? "";
        return text != "";
    }

    private void Answer(bool yes)
    {
        Settings = Settings with { LookUpGames = yes, InternetAnswered = true };
        Go(1);
    }

    private void Play(PlayersHere who)
    {
        Players = who;
        Go(1);
    }

    private void Leave()
    {
        // As its text says, also for somebody who had said yes before.
        if (!again) Settings = Settings with { LookUpGames = false };
        skipped = true;
        Players = PlayersHere.One;
        To(FirstPage.Done);
    }

    private SettingsView Build()
    {
        bool alone = page == FirstPage.Ask;
        int at = alone ? 0 : Math.Max(0, Array.IndexOf(Steps, page));
        bool first = page is FirstPage.Hello or FirstPage.Ask;
        (HintKey, string)[] hints = [rows[row].Change != null ? (HintKey.Change, "Change") : (HintKey.Accept, "Select"), .. !first || again ? [(HintKey.Back, "Back")] : Array.Empty<(HintKey, string)>(),
            .. first || page is FirstPage.Ready or FirstPage.Done ? Array.Empty<(HintKey, string)>() : [(HintKey.Reset, "Skip this step")]];
        return new(at, [.. rows.Select(one => one.Line)], row, Settings, false, hints)
        {
            Heading = page switch
            {
                FirstPage.Hello => "Welcome to Sofaro", FirstPage.Picture => "Can you read this well?", FirstPage.Games => Nothing ? "No games yet" : "Where are your games?", FirstPage.Consoles => "Old consoles",
                FirstPage.Internet or FirstPage.Ask => "Covers and texts", FirstPage.Models => "Your consoles", FirstPage.Sound => "How should it sound?", FirstPage.Start => "How should it start?", FirstPage.Players => "Who plays here?", _ => "All set"
            },
            Back = at > 0 ? Names[at - 1] : again ? "Settings" : "",
            Groups = alone ? ["Internet"] : Names
        };
    }
}
