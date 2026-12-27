namespace Sofaro.Core;

// Files: those of Steam are also kept on this PC.
public enum TrailerMode { Off, Stream, Files }
public enum ButtonSymbols { Automatic, Xbox, PlayStation, Neutral }
public enum StartPlace { Continue, AllGames, LastPlace, MainMenu }
public enum Loudness { Off, Quiet, Normal }

// What the player can change. The defaults are how Sofaro behaves without a settings file.
public sealed record Settings(float TextFactor = .8f, bool ReducedMotion = false,
    ButtonSymbols Symbols = ButtonSymbols.Automatic, bool SwapConfirm = false,
    int RepeatDelayMs = 400, int HoldMs = 450, bool LookUpGames = true,
    KeyLayout Keyboard = KeyLayout.Abc)
{
    // Home offers the import from Lumen until it was done or the player said "Not now".
    public bool OfferImport { get; init; } = true;

    public TrailerMode Trailers { get; init; } = TrailerMode.Stream;
    // The last choice on the stage of a trailer. It has no row of its own.
    public bool TrailerSound { get; init; } = true;

    public StartPlace StartWith { get; init; } = StartPlace.MainMenu;
    public Loudness Sounds { get; init; } = Loudness.Quiet;
    public Loudness Music { get; init; } = Loudness.Quiet;
    // What is heard where no console has music of its own.
    public Tune Tune { get; init; } = Tune.Orbit;
    public ConsoleMusic ConsoleMusic { get; init; } = ConsoleMusic.None;
    // Without a press for so long. 0 is off.
    public int ScreensaverMinutes { get; init; } = 5;
    // The whole picture, with everything on it. Never larger than 1: the pages are made for that much room at least.
    public float PictureSize { get; init; } = 1;
    // The newest part of "What is new" that the player has had on the screen.
    public int NewsSeen { get; init; }
    public bool HighContrast { get; init; }
    public PadKey DetailsKey { get; init; } = PadKey.Y;
    public PadKey SearchKey { get; init; } = PadKey.X;
    public PadKey PictureKey { get; init; } = PadKey.RightStick;
    public PadPlan Pad => new(SwapConfirm, DetailsKey, SearchKey, PictureKey);
    public Settings With(PadPlan plan) => this with { DetailsKey = plan.Details, SearchKey = plan.Search, PictureKey = plan.Picture };
    // In the details, in place of the title. Off: the large title is the approved look, and this was chosen.
    public bool GameLogos { get; init; }
    // While the menu lies over a game. Off: a game online would lose its connection.
    public bool PauseGames { get; init; } = true;
    public bool TwelveHours { get; init; } // The clock: 8:30 PM and not 20:30.
    public Intro Intro { get; init; } = Intro.Years;
    // The web apps in the main menu, and whether the player has read what the buttons do there.
    public bool Apps { get; init; } = true;
    public bool AppsKnown { get; init; }
    public bool RetroArchTold { get; init; } // That its own menu can open with ours.
    // Does nothing without a key of the player. Ask MayAskAchievements: with "Look up games on the internet" off, nothing leaves this PC.
    public bool OnlineAchievements { get; init; } = true;
    public bool MayAskAchievements => LookUpGames && OnlineAchievements;
    // The friends of the player on Discord see the game. Off until the player wants it.
    public bool Discord { get; init; }
    // A small window over the game. Off until the player wants it.
    public bool PlayMessages { get; init; }
    public bool WatchForGames { get; init; } = true;
    // What old consoles speak, by the name of a culture. Empty: as Windows.
    public string ConsolesSpeak { get; init; } = "";
    // Old games into formats that need less room, by itself. The old files are deleted afterwards, so the player has to switch it on.
    public bool ConvertGames { get; init; }
    // So many of the newest backups of each save stay. 0: all of them. One of each of the last weeks and the only good one stay anyway.
    public int BackupsKept { get; init; } = 10;
    // Vulkan and Direct3D 12 are saved only after the player has kept their picture.
    public RendererChoice Renderer { get; init; } = RendererChoice.Automatic;
    // Whose games are not shown. They stay in the library.
    public Launchers HiddenLaunchers { get; init; }
    // Beside those that Sofaro finds by itself.
    public OwnFolders GameFolders { get; init; } = OwnFolders.None;
    // Taken off that list, the last one first. A list of a launcher can still name games in them.
    public OwnFolders LeftFolders { get; init; } = OwnFolders.None;
    // A model of the player goes before the one of Sofaro. Off: his files only stand in where Sofaro has none.
    public bool OwnModels { get; init; }
    // How far a new player came on the first pages.
    public FirstPage First { get; init; }
    // The player has answered the question about the internet on the first pages. A no is kept, wherever they go on.
    public bool InternetAnswered { get; init; }
}
