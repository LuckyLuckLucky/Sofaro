using Sofaro.Application;
using Sofaro.Application.Saves;
using Sofaro.Core;

namespace Sofaro.Shell;

// What all pages share: the list, the settings, the game that runs, and which page is open.
internal sealed class Desk
{
    internal readonly PressGate Gate = new();
    internal readonly Hints Hints = new();
    internal int LastPad = -1; // The controller whose button was pressed last.
    internal readonly LumenOffer Offered = new();
    internal GameLibrary Games = null!;
    internal GameList List = null!;
    internal SettingsStore Store = null!;
    internal LaunchController Flow = null!;
    internal GameNews News = null!;
    internal FileCheck Files = null!;
    internal SessionFiles Sessions = null!;
    internal SaveCare? Saves; // Null in test runs.
    internal CaseRow Row = null!;
    internal LibraryProbe? Measures;
    internal bool Probe;
    internal string Folder = "";
    internal string? Playnite; // Only for tests: the folder that holds "Playnite".
    internal string? Warning;
    internal AppScreen Screen, Under; // Under is home or the shelf, also while details covers it.
    internal bool Usable; // The buttons belong to the pages in this frame.
    // View and Menu were held while Sofaro started. A model or a piece of music of the player that breaks it stays away until the next start.
    internal bool SafeStart;
    internal bool CanPause; // Windows can hold a game still.
    internal bool Booting; // The start screen is there, with its own sound.
    internal Action WatchIntro = () => { }; // Shows the chosen one again, from the settings and the setup.
    internal Action GameNeeded = () => { }; // Before something that a game which stands still could not do.
    internal bool Starting; // A was pressed in details and the answer about the files is still open.
    internal Selection? Displayed;
    internal Commands Repeating;
    internal long? Moved; // The frame of the last step in the list, for reaction.csv.
    internal HomePage Home = null!;
    internal KeyPage Keys = null!;
    internal RendererRun Renderer = null!;
    internal Action<long> OpenDetails = null!;
    internal Action OpenOptions = null!, OpenNames = null!;
    internal readonly Traces Traces;
    internal readonly QuickMenu Quick = new();
    internal readonly StartNotes Why = new();

    internal Desk() => Traces = new(this);

    internal Settings Settings => Store.Current;

    // Only while its game is selected.
    internal string? EndedNow => Why.Ended is { } last && List.Count > 0 && List.Current.Id == last.Game ? last.Text : null;
    internal const string NotConnected = "The drive with this game is not connected"; // As the last search has seen it.
    internal string? AwayNow => Why.Away != null && List.Count > 0 && List.Current.Id == Why.Away ? NotConnected : null;
    internal StartProblem? Unpacking; // The game that is shown is being unpacked at this moment.
    internal StartProblem? HeldNow => Why.Held is { } last && List.Count > 0 && List.Current.Id == last.Game ? last.Problem : null;

    // One page can stand for more than one screen, like home and the shelf.
    private readonly Dictionary<AppScreen, IScreen> pages = [];
    internal void Add(IScreen page, params AppScreen[] screens)
    {
        foreach (var screen in screens) pages[screen] = page;
    }

    internal IScreen Page => pages[Screen];
    internal IScreen? Layer; // Lies over the page, like the backups over the options. It has the buttons of the page.
    internal IScreen Here => Layer ?? Page;

    internal Func<bool> TrailerOpen = () => false;
    internal bool Trailing => TrailerOpen();
    internal Sound Sound = null!;

    // Every action the player feels goes through Felt. Sound listens.
    internal event Action<Feel>? OnFelt;
    internal void Felt(Feel feel) => OnFelt?.Invoke(feel);

    // For a press that a page took: a step that led nowhere was refused. The text of the licences moves without a trace.
    internal void Felt(Commands command, (AppScreen, IScreen?, int, string)? before)
    {
        if (OnFelt == null || command == default) return;
        Felt(command.Feels == Feel.Move && before == Place && Here.Rows is not { Licences: true } ? Feel.Refused : command.Feels);
    }
    internal (AppScreen, IScreen?, int, string)? Place => OnFelt == null ? null : (Screen, Layer, List.Index, $"{Here.Trace}|{List.Where}");

    // Milliseconds since the last input of any kind: a controller, a key or the mouse.
    private long touched = System.Environment.TickCount64;
    internal void Touch() => touched = System.Environment.TickCount64;
    internal long IdleMs => System.Environment.TickCount64 - touched;

    // The only way to another page. A button held across the change does nothing there.
    internal void Show(AppScreen next)
    {
        Lift();
        Page.Close();
        Screen = next;
        if (next is AppScreen.Home or AppScreen.Shelf) Under = next;
        if (next is AppScreen.Home or AppScreen.Shelf or AppScreen.Worlds or AppScreen.Consoles or AppScreen.Apps) Behind = next;
        Release();
        Starting = false;
        // These cover the 3D picture, so nothing behind them is drawn again.
        if (next is not (AppScreen.Menu or AppScreen.Settings or AppScreen.Places or AppScreen.Worlds or AppScreen.Consoles or AppScreen.Apps)) Displayed = null;
        Page.Open();
    }

    internal void Lift()
    {
        Layer?.Close();
        Layer = null;
    }

    internal Action OpenArt = () => { };
    internal IPcState Pc = new PcStandIn(); // The real one only in the program of the player, see Main.

    internal WebApp? App; // The web app that starts or runs. Null for every game.
    internal bool HasDiscord;
    internal bool HasApps; // Its browser is there, and the player wants them.
    private (WorldView[] From, bool Apps, bool Discord, WorldView[] All)? worlds;
    // An empty library says so, and does not offer films instead.
    internal WorldView[] Worlds
    {
        get
        {
            var games = List.Worlds;
            if (worlds is not { } known || !ReferenceEquals(known.From, games) || known.Apps != HasApps || known.Discord != HasDiscord)
                worlds = (games, HasApps, HasDiscord, HasApps && games.Length > 0 ? [.. games, WorldView.OfApps(WebApps.There(HasDiscord).Length)] : games);
            return worlds!.Value.All;
        }
    }

    internal bool HasWorlds; // The main menu is there. The older test runs know nothing of it.
    internal string Said = ""; // What home would say in its line. The main menu shows it too.
    internal readonly GameLogos Logos = new();
    internal bool Seen = true; // Sofaro is in front, no screensaver lies over it, and somebody was there in the last minutes.
    internal AppScreen Before = AppScreen.Worlds; // Where home was opened from: the main menu, or the choice of a console.
    internal AppScreen Behind; // The page that menu and settings lie over: home, the shelf or the main menu.

    // Back to where the menu was opened, or the options of a game. Games: a game has begun or one was chosen, and that is seen only there.
    internal void CloseMenu(bool games = false)
    {
        Keys.Close();
        Quick.Close();
        Store.Flush();
        Show(games || Screen is AppScreen.Details or AppScreen.Options ? Under : Behind);
    }

    // What is still held does nothing any more.
    internal void Release()
    {
        Gate.Reset();
        Repeating = default;
    }

    internal void Step(Action move)
    {
        try
        {
            move();
            Warning = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warning = "Selection could not be saved.";
        }
    }
}

// Why a game did not start, or ended at once.
internal sealed class StartNotes
{
    internal (string Game, string Text)? Ended; // An emulated game that closed right after its start.
    internal (string Game, string Reason)? Warned; // What the player was told about a doubtful start.
    internal string? Away; // The game that could not start because its drive is not there.
    // A restore stands in the way of this start. MayRun: the player can start it anyway.
    internal (string Game, StartProblem Problem)? Held;
}
