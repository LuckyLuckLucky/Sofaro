namespace Sofaro.Core;

public enum SettingsPreview { None, TextSize, Motion, Buttons, Bars, Intro }

// Less and More say whether left and right still change something. Opens marks a line that A opens or does.
// Own is a value the player set where Sofaro would choose by itself. Not every line can be selected.
public sealed record SettingsLine(string Name, string Value, string Help, SettingsPreview Preview = SettingsPreview.None,
    bool Less = false, bool More = false, bool Opens = false, bool Own = false)
{
    // The same on every controller, for screen.csv. Null when it is the name.
    public string? Plain { get; init; }
}

// Everything the settings screen shows. A new object means something changed.
public sealed record SettingsView(int Group, SettingsLine[] Lines, int Selected, Settings Settings, bool Licences,
    (HintKey Key, string Label)[] Hints)
{
    // The options of a game use the same screen.
    public string Heading { get; init; } = "Settings";
    public string Back { get; init; } = "Home";
    public string[] Groups { get; init; } = [];

    // For the preview of that name: what stands below each bar, and how much of the full height it has.
    public (string Label, float Part)[]? Bars { get; init; }

    public SettingsPreview Preview => Lines[Selected].Preview;

    // For screen.csv: where the selection is and what it shows.
    public string Trace => Licences ? "Licences" : $"{Groups[Group]}/{Lines[Selected].Plain ?? Lines[Selected].Name}/{Lines[Selected].Value}";
}

public sealed record AppInfo(string Version, string Renderer, string Folder);

// What the group Library shows. Sources are ready lines: name, and number of games or the problem.
public sealed record LibraryInfo((string Name, string Value)[] Sources, (string Id, string Title)[] Hidden, bool Searching)
{
    // What a source could not do, by the name it has in Sources. It is longer than a row.
    public (string Name, string Problem)[] Problems { get; init; } = [];

    // The value of the row "Import from Lumen". Null when there is nothing to import from.
    public string? Import { get; init; }

    // Why the covers from there stand still.
    public string? ImportProblem { get; init; }

    // The value of the row "Names to check": how many games lack something. Null when there is nothing to ask.
    public string? Names { get; init; }
    // The same for PC games that stand there twice.
    public string? Twins { get; init; }
    // How many games are not whole, unknown or there twice. Null: none.
    public string? Questions { get; init; }

    // There are games of consoles, so there is something to check about emulators.
    public bool Emulators { get; init; }

    // The value of the row "Your own keys". Null: the row is not there.
    public string? Keys { get; init; }

    // Who plays now, for the row "Profiles". Null: the row is not there.
    public string? Profile { get; init; }

    // There is a launcher that could bring a game.
    public bool Install { get; init; }
    // Games are searched for, so the player can name folders.
    public bool Folders { get; init; }

    // The value of the row "Copies of your backups". Null: this run makes none.
    public string? Copies { get; init; }

    // Trailers of Steam that lie on this PC, and why there are no more. Null without any.
    public (int Count, long Bytes)? Kept { get; init; }
    public string? KeptProblem { get; init; }

    // YouTube's player needs a part of Windows that this PC does not have.
    public bool NoYouTube { get; init; }

    // The player gave no key for achievements, so nobody can be asked.
    public bool NoAchievementKey { get; init; }

    // Which music was found, or where it belongs. Null while music is off.
    public string? Music { get; init; }

    public static readonly LibraryInfo None = new([], [], false);
}

public sealed class SettingsMenu
{
    // Rows that do nothing yet. The package that makes one work takes its name out here.
    public static readonly IReadOnlySet<string> NotYet = DiscordApplication == "" ? new HashSet<string> { DiscordRow } : [];
    private const string DiscordRow = "Show the game in Discord";
    // Sofaro's own number at discord.com/developers, which Discord asks for. It is public. Empty: Sofaro has none yet, and the row is not there.
    public const string DiscordApplication = "";
    public static readonly (string Name, float Factor)[] TextSizes = [.. SettingsValues.TextSizes.Select(s => (s.Name, s.Factor))];

    private sealed record Option(string Name, string Help, SettingsPreview Preview, string[] Values,
        Func<Settings, int> Index, Func<Settings, int, Settings> With)
    {
        // With a controller of PlayStation its buttons have other names.
        public (string Name, string Help)? Sony { get; init; }
        public PadAction? Action { get; init; }
    }

    internal static readonly string[] ModelChoices = ["Made by Sofaro", "My own first"];
    private static readonly string[] Switch = ["Off", "On"];
    private static readonly string[] PadKeys = ["X / Square", "Y / Triangle", "Right stick", "Left stick"]; // In the order of PadKey.
    private static Option Moved(string name, PadAction action, string help) => new(name, help + " If another action has the button already, the two change places.", SettingsPreview.None, PadKeys,
        s => (int)s.Pad.Of(action), (s, i) => s.With(s.Pad.With(action, (PadKey)i))) { Action = action };
    private static readonly (string Group, Option[] Options)[] All =
    [
        ("Display", [
            new("Text size", "Makes all text in Sofaro larger. The games themselves do not change.", SettingsPreview.TextSize,
                [.. SettingsValues.TextSizes.Select(s => s.Name)],
                s => Array.FindIndex(SettingsValues.TextSizes, t => t.Factor == s.TextFactor),
                (s, i) => s with { TextFactor = SettingsValues.TextSizes[i].Factor }),
            new("Reduced motion", "Covers and screens change at once instead of sliding.", SettingsPreview.Motion, Switch,
                s => s.ReducedMotion ? 1 : 0, (s, i) => s with { ReducedMotion = i == 1 }),
            new("High contrast", "White text on dark ground, also over covers, and a thicker frame around the selection.", SettingsPreview.None, Switch,
                s => s.HighContrast ? 1 : 0, (s, i) => s with { HighContrast = i == 1 }),
            new("Start with", "What Sofaro shows after it has started: the main menu, the games played last, all games, or the place where you left.", SettingsPreview.None,
                ["Main menu", "Continue", "All games", "Last place"], s => s.StartWith == StartPlace.MainMenu ? 0 : 1 + (int)s.StartWith,
                (s, i) => s with { StartWith = i == 0 ? StartPlace.MainMenu : (StartPlace)(i - 1) }),
            new("Start animation", IntroHelp, SettingsPreview.Intro, Intros.Names,
                s => (int)s.Intro, (s, i) => s with { Intro = (Intro)i }),
            new("Apps", "YouTube, Netflix, Disney+, Prime Video, Twitch, Spotify and a Browser in the main menu, which begins with Google. Only the one you open goes to the internet, in Edge, with a folder of its own. Discord is there too when it is installed.", SettingsPreview.None, Switch,
                s => s.Apps ? 1 : 0, (s, i) => s with { Apps = i == 1 }),
            new("Screensaver", "Shows pictures of your games when no button was pressed for so long. Any button brings back what was there.", SettingsPreview.None,
                [.. SettingsValues.Screensaver.Select(m => m == 0 ? "Off" : $"{m} minutes")], s => Array.IndexOf(SettingsValues.Screensaver, s.ScreensaverMinutes),
                (s, i) => s with { ScreensaverMinutes = SettingsValues.Screensaver[i] }),
            new("Models", "What stands there when you choose a console or a world. \"My own first\" shows the files of your folder for models, and Sofaro fills the gaps.", SettingsPreview.None, ModelChoices,
                s => s.OwnModels ? 1 : 0, (s, i) => s with { OwnModels = i == 1 }),
            new("Game logos", "The details show the logo of a game in place of its title, when one is known and can be read well.", SettingsPreview.None, Switch,
                s => s.GameLogos ? 1 : 0, (s, i) => s with { GameLogos = i == 1 }),
            new("Clock", "How Sofaro writes the time of day.", SettingsPreview.None, ["24 hours", "12 hours"],
                s => s.TwelveHours ? 1 : 0, (s, i) => s with { TwelveHours = i == 1 }),
            new("Size of the picture", "Makes everything smaller, so more fits on the screen: rows, pictures of buttons and text. The games themselves do not change.", SettingsPreview.None,
                [.. SettingsValues.PictureSizes.Select(percent => $"{percent} %")], s => Array.IndexOf(SettingsValues.PictureSizes, (int)MathF.Round(s.PictureSize * 100)),
                (s, i) => s with { PictureSize = SettingsValues.PictureSizes[i] / 100f })
        ]),
        ("Sound", [
            new("Sounds", "Soft sounds for moving, choosing and going back.", SettingsPreview.None,
                Enum.GetNames<Loudness>(), s => (int)s.Sounds, (s, i) => s with { Sounds = (Loudness)i }),
            new("Music", "Plays while you choose a game. It is silent during games and trailers.", SettingsPreview.None,
                Enum.GetNames<Loudness>(), s => (int)s.Music, (s, i) => s with { Music = (Loudness)i }),
            new("What is played", "Three pieces made for Sofaro, or your own files. A console with music of its own keeps it.", SettingsPreview.None,
                ["Orbit", "Night", "Sunday", "My own files"], s => (int)s.Tune, (s, i) => s with { Tune = (Tune)i }),
            new("Messages while you play", "A small message and a sound when a game writes down a new achievement on this PC. Steam and RetroArch show their own. Nothing is put into the game, and in exclusive fullscreen there is only the sound.", SettingsPreview.None, Switch,
                s => s.PlayMessages ? 1 : 0, (s, i) => s with { PlayMessages = i == 1 })
        ]),
        ("Controller", [
            new("Button symbols", "Which button symbols Sofaro shows in its hints.", SettingsPreview.Buttons,
                Enum.GetNames<ButtonSymbols>(), s => (int)s.Symbols, (s, i) => s with { Symbols = (ButtonSymbols)i }),
            new("Swap A and B", "Confirm and Back change places. The keyboard stays as it is.", SettingsPreview.Buttons, Switch,
                s => s.SwapConfirm ? 1 : 0, (s, i) => s with { SwapConfirm = i == 1 })
                { Sony = ("Swap Cross and Circle", "Confirm and Back change places. The keyboard stays as it is.") },
            new("Delay before repeating", "How long a direction is held before it repeats.", SettingsPreview.None,
                Milliseconds(SettingsValues.Delays), s => Array.IndexOf(SettingsValues.Delays, s.RepeatDelayMs),
                (s, i) => s with { RepeatDelayMs = SettingsValues.Delays[i] }),
            new("Hold View + Menu", "How long both buttons are held to switch between a game and Sofaro.", SettingsPreview.None,
                Milliseconds(SettingsValues.Holds), s => Array.IndexOf(SettingsValues.Holds, s.HoldMs),
                (s, i) => s with { HoldMs = SettingsValues.Holds[i] })
                { Sony = ("Hold Create + Options", "How long both buttons are held to switch between a game and Sofaro. On a controller of the PlayStation 4, Create is called Share.") },
            new("Pause the game in the menu", "The game stands still while Sofaro's menu lies over it. A game you play online can lose its connection: its own options can leave it out. Sofaro does not hold a game when it finds a guard against cheating, but it cannot find every one. Needs Windows 11.",
                SettingsPreview.None, Switch, s => s.PauseGames ? 1 : 0, (s, i) => s with { PauseGames = i == 1 }),
            Moved("Button for details", PadAction.Details, "Opens the details and options of a game, and writes a space on the keyboard on the screen."),
            Moved("Button for search", PadAction.Search, "Opens the search. In the settings it resets a row, on the keyboard on the screen it deletes."),
            Moved("Button for the large picture", PadAction.Picture, "Shows the game over the whole screen."),
            new("Keyboard layout", "The keys on the screen, for searching and typing with the controller. ABC needs the fewest steps.", SettingsPreview.None,
                ["ABC", "QWERTY", "QWERTZ"], s => (int)s.Keyboard, (s, i) => s with { Keyboard = (KeyLayout)i })
        ])
    ];

    internal static string WatchHelp(Settings settings) => settings.Sounds == Loudness.Off ? Say.It("Over the whole screen. Without its sound, because the sounds are off. Any button ends it.")
        : Say.It("Over the whole screen and with its sound. Any button ends it.");
    internal const string IntroHelp = "What you see while Sofaro starts. Any button ends it, and it never makes the start longer.";
    // With reduced motion there is only the name, whatever is chosen.
    internal static string IntroHelpFor(Settings settings) => settings.ReducedMotion && settings.Intro != Intro.Off ? "Reduced motion is on, so only the name Sofaro stands there for a moment." : IntroHelp;
    // Also on the first pages: what the player says yes to there is the same.
    public const string WhoSees = "Covers and facts for your games. Steam gets the titles of PC games and your country. libretro.com and GitHub see which covers are loaded, and GitHub which ports you have. With a key of your own, Twitch checks it, IGDB sees which games you have and SteamGridDB which one you look at. When you look for a manual, Steam and the Internet Archive see for which game.";

    // Stands in the group Library between the search and its results.
    private static readonly Option LookUp = new("Look up games on the internet",
        WhoSees, SettingsPreview.None, Switch,
        s => s.LookUpGames ? 1 : 0, (s, i) => s with { LookUpGames = i == 1 });

    private static readonly Option Trailers = new("Trailers", "The button beside Play. Files of Playnite are played first, others come from Steam or YouTube while you watch. YouTube then sees which trailer you watch.", SettingsPreview.None,
        ["Off", "Stream", "Small files"], s => (int)s.Trailers, (s, i) => s with { Trailers = (TrailerMode)i });
    private static readonly Option Achievements = new("Online achievements", "Which achievements your old console games and games of Steam have, and your progress. Needs a key of your own from RetroAchievements or Steam, and only they see it. Only while looking up games is on.", SettingsPreview.None, Switch,
        s => s.OnlineAchievements ? 1 : 0, (s, i) => s with { OnlineAchievements = i == 1 });
    private static readonly Option[] LibraryAll =
    [
        LookUp, Trailers,
        Achievements,
        new("Convert old games", "Discs and cartridges in a large format become CHD, RVZ, ZIP and the like, one after the other, while no game runs. Nothing of a game is changed or left out: every byte is compared, and only then the old files are deleted. The small track list of a CD is kept.", SettingsPreview.None, Switch, s => s.ConvertGames ? 1 : 0, (s, i) => s with { ConvertGames = i == 1 }),
        new("Look for new games by itself", "Games you copy or install appear a moment later. What lies on a USB disk or in any other place appears when you come back to Sofaro from another window. Never while a game runs.", SettingsPreview.None, Switch,
            s => s.WatchForGames ? 1 : 0, (s, i) => s with { WatchForGames = i == 1 }),
        new(DiscordRow, "Your friends on Discord see which game you play, on which console, and since when. Discord has to be open on this PC. Sofaro tells it nothing else.", SettingsPreview.None, Switch,
            s => s.Discord ? 1 : 0, (s, i) => s with { Discord = i == 1 }),
        new("Backups of each save", "Counts backups made after playing. Older ones go with the next new one, but never the last one of each of the last eight weeks or the only good one, and none while the drive is almost full. Of the copies you make during a game the last ten stay, with every number.", SettingsPreview.None,
            [.. SettingsValues.Backups.Select(n => n == 0 ? "All" : $"{n}")], s => Array.IndexOf(SettingsValues.Backups, s.BackupsKept), (s, i) => s with { BackupsKept = SettingsValues.Backups[i] }),
        new("Language of the consoles", "What games for GameCube, Wii U, Switch, PlayStation 3 and PS Vita speak, where they know the language. It counts as soon as you set up the emulator on the page \"Emulators\", and there again after a change. A language you have chosen in an emulator yourself stays.", SettingsPreview.None,
            [.. SettingsValues.Languages.Select(one => one.Name)], s => Array.FindIndex(SettingsValues.Languages, one => one.Culture == s.ConsolesSpeak), (s, i) => s with { ConsolesSpeak = SettingsValues.Languages[i].Culture })
    ];
    // The last row of Display. RendererRow decides what it does.
    private static readonly Option RendererOption = new("Renderer", "", SettingsPreview.None, Enum.GetNames<RendererChoice>(), s => (int)s.Renderer, (s, _) => s);
    private const string KeptHelp = "Files of Playnite are played first. Trailers from Steam are also kept on this PC, about 30 MB each, and then play without internet.";

    private readonly SettingsLine[] about;
    private readonly Option[][] options;
    private readonly Option[] library; // The values between the search and what follows it.
    private readonly string[] groups;
    private readonly RendererRow? renderer;
    private int group, row;
    private bool licences, sure; // Sure: asked once whether the kept trailers should go.
    private LibraryInfo info = LibraryInfo.None;
    private Hint pad = Hint.Neutral;

    public Settings Settings { get; private set; }
    public SettingsView View { get; private set; }

    // What A does in the group Library. The caller starts it and reports the result with Update.
    public Action? Search { get; init; }
    public Action<string>? ShowAgain { get; init; }
    public Action? Import { get; init; }
    public Action? Names { get; init; }
    public Action? Twins { get; init; }
    public Action? Questions { get; init; }
    public Action? Emulators { get; init; }
    public Action? OwnKeys { get; init; }
    public Action? Copies { get; init; }
    public Action? Install { get; init; }
    public Action? Folders { get; init; }
    public Action? Profiles { get; init; }
    public Action? DeleteTrailers { get; init; }
    // Without it the row that opens the test page is not there.
    public Action? TestPads { get; init; }
    public Action? ConsoleTunes { get; init; }
    // Shows the chosen start animation as it is at the start. Without it the row is not there.
    public Action? WatchIntro { get; init; }
    // Without it the row that shows the first pages again is not there.
    public Action? FirstPages { get; init; }
    public Action? News { get; init; }
    // Without it the row about this PC is not there.
    public Action? ThisPc { get; init; }
    public Action? Phone { get; init; }
    // Without it the row about a file for another PC is not there.
    public Action? Transfer { get; init; }
    // Without it the row about a report is not there.
    public Action? Report { get; init; }

    // Hidden are the names of rows that are not shown. A group without a row is left out.
    // Limited: a child sits there. Without the library and everything that leads out of its games.
    public SettingsMenu(Settings settings, AppInfo info, IReadOnlySet<string>? hidden = null, RendererRow? renderer = null, bool limited = false)
    {
        this.limited = limited;
        Settings = settings;
        if (limited) hidden = new HashSet<string>(hidden ?? NotYet) { "Apps", "Messages while you play" };
        this.renderer = renderer;
        var shown = All.Select(g => (g.Group, Options: g.Options.Where(o => !(hidden ?? NotYet).Contains(o.Name)).ToArray())).Where(g => g.Options.Length > 0).ToArray();
        options = [.. shown.Select(g => renderer != null && g.Group == "Display" ? [.. g.Options, RendererOption] : g.Options)];
        library = [.. LibraryAll.Where(o => !(hidden ?? NotYet).Contains(o.Name))];
        groups = [.. shown.Select(g => g.Group), .. limited ? [] : new[] { "Library" }, "About"];
        SettingsLine Fact(string name, string value) => new(name, value, "", SettingsPreview.None, false, false);
        about = [Fact("Version", info.Version), Fact("Renderer", info.Renderer), Fact("Data folder", info.Folder),
            Fact("Source code", "github.com/LuckyLuckLucky/Sofaro") with { Help = "Sofaro is free software under the GNU General Public License 3.0. You may use it, change it and share it." },
            Fact("Licences", "") with { Help = "The licence of Sofaro, and the open-source software it is built with.", Opens = true }];
        View = Build();
    }

    // Which group is open. The name in the code, whatever language is shown.
    public string Open => groups[group];

    private readonly bool limited;
    private bool Library => !limited && group == options.Length;
    private bool About => group == groups.Length - 1;
    private SettingsLine[] AboutLines => [.. about, .. Doors.Select(door => door.Line)];
    private (SettingsLine Line, Action Does)[] Doors => [.. new (SettingsLine, Action?)[]
    {
        (new(Say.It("What is new"), "", Say.It("What Sofaro has learned with its last updates."), Opens: true), News),
        (new("First pages", "", "What a new player sees at the first start.", Opens: true), FirstPages),
        (new("This PC", "", "What games need from Windows, and whether it is there. For a game that does not start.", Opens: true), ThisPc),
        (new(Say.It("On the phone"), "", Say.It("How to play on your phone or tablet while this PC does the work."), Opens: true), Phone),
        (new("Settings for another PC", "", "Saves them to a file, for example on a USB stick, or takes one over.", Opens: true), Transfer),
        (new("Report", "", "When something is wrong: a text file for somebody who helps you. You read it first, and Sofaro sends nothing.", Opens: true), Report)
    }.Take(limited ? 1 : int.MaxValue).Where(door => door.Item2 != null).Select(door => (door.Item1, door.Item2!))];
    private int AfterValues => 1 + library.Length;
    // The last row of a group can open a page.
    private (SettingsLine Line, Action Does)? Door => Library || About ? null : groups[group] switch
    {
        "Display" when WatchIntro != null && Settings.Intro != Intro.Off => (new(Say.It("Watch the start animation"), "", WatchHelp(Settings), SettingsPreview.Intro, Opens: true), WatchIntro),
        "Controller" when TestPads != null => (new("Test the controller", "", "Shows every button, stick and trigger while you press it, for each controller.", Opens: true), TestPads),
        "Sound" when ConsoleTunes != null => (new(Say.It("Music of the consoles"), "", Say.It("A piece or a file of your own for each console. It is heard while the console is chosen."), Opens: true), ConsoleTunes),
        _ => null
    };
    private bool OnDoor => Door != null && row == options[group].Length;

    // The rows between the values and the sources. Each is there only while it has something to say.
    private enum Extra { Profiles, Folders, Install, Kept, Names, Questions, Twins, Emulators, Keys, Copies, Import }
    private static Extra[] Extras(LibraryInfo info) => [.. new[] { Extra.Profiles, Extra.Folders, Extra.Install, Extra.Kept, Extra.Names, Extra.Questions, Extra.Twins, Extra.Emulators, Extra.Keys, Extra.Copies, Extra.Import }.Where(one => one switch { Extra.Kept => info.Kept != null, Extra.Names => info.Names != null, Extra.Twins => info.Twins != null, Extra.Emulators => info.Emulators, Extra.Questions => info.Questions != null, Extra.Install => info.Install, Extra.Folders => info.Folders, Extra.Profiles => info.Profile != null, Extra.Keys => info.Keys != null, Extra.Copies => info.Copies != null, _ => info.Import != null })];
    private Extra? Chosen => Library && row >= AfterValues && row < BeforeSources ? Extras(info)[row - AfterValues] : null;
    private Launchers? OnLauncher => Library && row >= BeforeSources && row < BeforeSources + info.Sources.Length ? Launcher.Of(info.Sources[row - BeforeSources].Name) : null;
    private int BeforeSources => AfterValues + Extras(info).Length;
    // The value that is selected, if it is one.
    private Option? Selected => Library ? row >= 1 && row < AfterValues ? library[row - 1] : null : About || OnDoor ? null : options[group][row];
    private int Rows => Library ? BeforeSources + info.Sources.Length + info.Hidden.Length : About ? AboutLines.Length : options[group].Length + (Door != null ? 1 : 0);

    // The way back from a screen that was opened from somewhere else.
    public void ToLibrary()
    {
        if (limited) return;
        (group, row) = (options.Length, 0);
        View = Build();
    }

    // The controller in the hand of the player. Which symbols it gets is a setting, and the names follow it.
    public void Use(Hint next)
    {
        if (next == pad || next == Hint.Keyboard) return;
        pad = next;
        View = Build();
    }

    // The settings were changed by something else than this screen.
    public void Take(Settings next)
    {
        Settings = next;
        row = Math.Min(row, Rows - 1); // A row can be gone with a value.
        View = Build();
    }

    public void Update(LibraryInfo next)
    {
        if (next.Music == info.Music && next.Searching == info.Searching && next.Import == info.Import && next.Names == info.Names && next.Twins == info.Twins && next.Questions == info.Questions && next.Emulators == info.Emulators && next.Keys == info.Keys && next.Copies == info.Copies && next.Install == info.Install && next.Folders == info.Folders && next.Profile == info.Profile && next.ImportProblem == info.ImportProblem && next.Kept == info.Kept && next.KeptProblem == info.KeptProblem && next.NoYouTube == info.NoYouTube && next.NoAchievementKey == info.NoAchievementKey && next.Sources.SequenceEqual(info.Sources) && next.Problems.SequenceEqual(info.Problems) && next.Hidden.SequenceEqual(info.Hidden)) return;
        if (Library && row >= AfterValues) row = Stays(next);
        bool music = next.Music != info.Music;
        info = next;
        if (info.Kept == null) sure = false;
        if (!Library && !music) return;
        row = Math.Min(row, Rows - 1);
        View = Build();
    }

    // The selection stays on what it stands on when something above it comes or goes. When that goes itself, the nearest one of
    // the same kind has it, and without one the row above them.
    private int Stays(LibraryInfo next)
    {
        var extras = Extras(next);
        if (Chosen is { } one) return AfterValues + (Array.IndexOf(extras, one) is >= 0 and var at ? at : extras.Count(other => other < one) - 1);
        int first = AfterValues + extras.Length, source = row - BeforeSources, game = source - info.Sources.Length;
        if (game < 0) return first + Nearest(Array.FindIndex(next.Sources, other => other.Name == info.Sources[source].Name), source, next.Sources.Length);
        return first + next.Sources.Length + Nearest(Array.FindIndex(next.Hidden, other => other.Id == info.Hidden[game].Id), game, next.Hidden.Length);

        static int Nearest(int found, int before, int count) => found >= 0 ? found : Math.Min(before, count - 1);
    }

    private static string[] Milliseconds(int[] steps) => [.. steps.Select(ms => $"{ms} ms")];

    public void Section(int step)
    {
        int next = Math.Clamp(group + step, 0, groups.Length - 1);
        if (licences || next == group) return;
        sure = false;
        renderer?.Leave();
        group = next;
        came = null;
        // Only the licences can be opened. The facts above them are there to be read.
        row = About ? about.Length - 1 : 0;
        View = Build();
    }

    // The buttons as they were when the player came to this row. Each step on the way to a free button changes places with that plan and not with
    // the step before, or the other two actions would stand somewhere else in the end.
    private PadPlan? came;

    public void Move(int step)
    {
        if (licences) return;
        // The facts above the licences are there to be read.
        int next = Math.Clamp(row + step, About ? about.Length - 1 : 0, Rows - 1);
        if (next == row) return;
        (row, sure, came) = (next, false, null);
        renderer?.Leave();
        View = Build();
    }

    public void Change(int step)
    {
        if (Selected == RendererOption) Show(() => renderer!.Change(Settings, step));
        else if (Selected is { } option) Set(option, Math.Clamp(option.Index(Settings) + step, 0, option.Values.Length - 1));
    }

    // Takes the next value and starts again after the last one.
    public void Accept()
    {
        if (Selected == RendererOption) Show(() => Settings = renderer!.Accept(Settings));
        else if (Selected is { } option) Set(option, (option.Index(Settings) + 1) % option.Values.Length);
        else if (Library)
        {
            if (row == 0) Search?.Invoke();
            else if (Chosen == Extra.Import) Import?.Invoke();
            else if (Chosen == Extra.Names) Names?.Invoke();
            else if (Chosen == Extra.Twins) Twins?.Invoke();
            else if (Chosen == Extra.Questions) Questions?.Invoke();
            else if (Chosen == Extra.Emulators) Emulators?.Invoke();
            else if (Chosen == Extra.Keys) OwnKeys?.Invoke();
            else if (Chosen == Extra.Copies) Copies?.Invoke();
            else if (Chosen == Extra.Install) Install?.Invoke();
            else if (Chosen == Extra.Folders) Folders?.Invoke();
            else if (Chosen == Extra.Profiles) Profiles?.Invoke();
            else if (Chosen == Extra.Kept)
            {
                // The second press deletes.
                if (sure) DeleteTrailers?.Invoke();
                sure = !sure;
                View = Build();
            }
            else if (OnLauncher is { } launcher) Now(Settings with { HiddenLaunchers = Settings.HiddenLaunchers ^ launcher });
            else if (row >= BeforeSources + info.Sources.Length) ShowAgain?.Invoke(info.Hidden[row - BeforeSources - info.Sources.Length].Id);
        }
        else if (OnDoor) Door!.Value.Does();
        else if (row >= about.Length) Doors[row - about.Length].Does();
        else if (!licences)
        {
            licences = true;
            View = Build();
        }
    }

    public void Reset()
    {
        if (Selected == RendererOption) Show(renderer!.Reset);
        // One alone could push another one away from its place.
        else if (Selected is { Action: not null })
        {
            came = null;
            Now(Settings.With(new PadPlan()));
        }
        else if (Selected is { } option) Set(option, option.Index(new()));
    }

    // False: the screen itself closes.
    public bool Back()
    {
        if (sure || renderer?.Leave() == true)
        {
            sure = false;
            View = Build();
            return true;
        }
        if (!licences) return false;
        licences = false;
        View = Build();
        return true;
    }

    private void Show(Action change)
    {
        change();
        View = Build();
    }

    private void Set(Option option, int index)
    {
        Now(option.With(option.Action == null ? Settings : Settings.With(came ??= Settings.Pad), index));
    }

    private void Now(Settings next)
    {
        if (next == Settings) return;
        Settings = next;
        View = Build();
    }

    private SettingsLine[] LibraryLines() =>
    [
        new("Search for games now", info.Searching ? "Searching…" : "", "Sofaro also searches by itself after every start.", Opens: true),
        .. library.Select(option => option == Achievements && info.NoAchievementKey ? Line(option) with { Help = "This needs a key of your own from RetroAchievements or Steam, and there is none yet." }
            : option != Trailers ? Line(option) : Line(Trailers) with { Help = Settings is { LookUpGames: false, Trailers: not TrailerMode.Off } ? "Only trailers that are on this PC, because looking up games is off." : info.KeptProblem != null && Settings.Trailers == TrailerMode.Files ? info.KeptProblem : Settings.Trailers == TrailerMode.Files ? KeptHelp
            : info.NoYouTube && Settings.Trailers == TrailerMode.Stream ? "Files of Playnite are played first, others come from Steam. Trailers from YouTube need Microsoft Edge WebView2, which this PC does not have." : Trailers.Help }),
        .. info.Profile is { } plays ? [new SettingsLine(Say.It("Profiles"), plays, Say.It("Favourites and hours for each one who plays here, and an age limit for children."), Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Folders ? [new SettingsLine(Say.It("Game folders"), Settings.GameFolders.All.Length is > 0 and var own ? $"{own}" : "", Say.It("Folders of your own with PC games or old games, beside those that Sofaro finds by itself."), Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Install ? [new SettingsLine(Say.It("Install a game"), "", Say.It("Games from Steam, Epic Games and GOG that are not on this PC. Their launchers do the work."), Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Kept is { } kept ? [new SettingsLine("Delete kept trailers", sure ? $"Delete {kept.Count} now?" : Size(kept.Bytes), "The trailers from Steam on this PC. Files of Playnite are not touched. When a game has been gone for 30 days, its trailer goes by itself.", Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Names is { } names ? [new SettingsLine("Names to check", names, "Games that Sofaro did not find in the database, or found more than once. You say which one it is.", Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Questions is { } questions ? [new SettingsLine(Say.It("Games with a question"), questions, Say.It("Games that are not complete, that nobody knows, or that stand there twice. Nothing is changed by itself."), Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Twins is { } twins ? [new SettingsLine("The same game twice?", twins, "Games of one name that came from two places, or that you have for several consoles. You say whether it is one game or two.", Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Emulators ? [new SettingsLine("Emulators", "", "Which of your consoles have everything they need. An emulator that is missing can be loaded there from its makers, on GitHub, dolphin-emu.org or libretro.com. They are only asked when you want it.", Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Keys is { } keys ? [new SettingsLine(Say.It("Your own keys"), keys, Say.It("For SteamGridDB, IGDB, RetroAchievements and Steam. Windows keeps them, and each one goes only to its own service."), Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Copies is { } copies ? [new SettingsLine(Say.It("Copies of your backups"), copies, Say.It("A second copy of every backup, on another drive or in a folder that OneDrive, Dropbox or another program keeps in its cloud."), Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Import is { } import ? [new SettingsLine("Import from Lumen", import, info.ImportProblem ?? "Play time, covers, texts, lists and hidden games from Lumen and Playnite. You see first what would happen.", Opens: true)]
            : Array.Empty<SettingsLine>(),
        .. info.Sources.Select(source => Launcher.Of(source.Name) is { } launcher
            ? new SettingsLine(source.Name, Settings.Hides(launcher) ? "Hidden" : source.Value, info.Problems.FirstOrDefault(one => one.Name == source.Name).Problem ?? (Settings.Hides(launcher) ? "Its games are not shown. They come back as soon as you show them again." : "Where your games come from. You can hide the games of this launcher."), Opens: true)
            : new SettingsLine(source.Name, source.Value, info.Problems.FirstOrDefault(one => one.Name == source.Name).Problem ?? "Where your games come from.")),
        .. info.Hidden.Select(game => new SettingsLine(game.Title, "Hidden", "This game is installed, but Sofaro does not show it.", Opens: true))
    ];

    private static string Size(long bytes) => bytes < 1L << 30 ? $"{Math.Max(1, bytes >> 20)} MB"
        : (bytes / (double)(1L << 30)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB";

    private SettingsLine Line(Option option)
    {
        if (option == RendererOption) return renderer!.Line(Settings);
        int index = option.Index(Settings);
        var (name, help) = option.Sony is { } sony && Keys.Shown(Settings.Symbols, pad) == Hint.PlayStation ? sony : (option.Name, option.Name == "What is played" && Settings.Tune == Tune.Mine && info.Music != null ? info.Music : option.Preview == SettingsPreview.Intro ? IntroHelpFor(Settings) : option.Help);
        return new(name, option.Values[index], help, option.Preview, index > 0, index < option.Values.Length - 1) { Plain = name == option.Name ? null : option.Name };
    }

    private SettingsView Build()
    {
        var lines = About ? AboutLines : Library ? LibraryLines() : [.. options[group].Select(Line), .. Door is { } door ? [door.Line] : Array.Empty<SettingsLine>()];
        (HintKey, string)[] hints = licences ? [(HintKey.Scroll, "Scroll"), (HintKey.Back, "Back")]
            : Library && Selected == null ? [.. row == 0 ? [(HintKey.Accept, "Search")] : Chosen is Extra.Import or Extra.Names or Extra.Twins or Extra.Questions or Extra.Emulators or Extra.Keys or Extra.Copies or Extra.Install or Extra.Folders or Extra.Profiles ? [(HintKey.Accept, "Open")] : Chosen == Extra.Kept ? [(HintKey.Accept, sure ? "Delete" : "Choose")] : OnLauncher is { } launcher ? [(HintKey.Accept, Settings.Hides(launcher) ? "Show" : "Hide")] : row >= BeforeSources + info.Sources.Length ? [(HintKey.Accept, "Show again")]
                : Array.Empty<(HintKey, string)>(), (HintKey.Back, "Back"), (HintKey.Section, "Section")]
            : Selected == RendererOption ? renderer!.Hints(Settings)
            : About || OnDoor ? [(HintKey.Accept, "Open"), (HintKey.Back, "Back"), (HintKey.Section, "Section")]
            : [(HintKey.Change, "Change"), (HintKey.Back, "Back"), (HintKey.Reset, "Reset to default"), (HintKey.Section, "Section")];
        return new(group, lines, row, Settings, licences, hints) { Groups = groups };
    }
}
