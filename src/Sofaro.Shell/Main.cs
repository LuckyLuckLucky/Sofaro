using Godot;
using System.Diagnostics;
using Sofaro.Application;
using Sofaro.Application.Saves;
using Sofaro.Core;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

public partial class Main : Control
{
    private readonly Desk desk = new();
    private readonly WindowsGameTracker tracker = new();
    private readonly StayAwake awake = new();
    private PadWatch? pads;
    private readonly GamePause pause = new(new ProcessHold());
    private (string Game, System.Threading.Tasks.Task<bool> Guarded)? guard; // Whether the running game has a guard against cheating.
    private bool? mayPause; // Whether the player wants this game to stand still. Null: no menu lies over it.

    // Why the game was not held although the player wants it. It reads the controller too then, so the menu says it.
    private string? GoesOn() => !pause.Works ? Say.It("It goes on under the menu: only Windows 11 can hold a game")
        : guard?.Guarded is { IsCompletedSuccessfully: true, Result: true } ? Say.It("It goes on: this game may have a guard against cheating")
        : pause.Refused ? Say.It("It goes on: Windows does not let Sofaro hold this game") : null;
    private ArtPage? art;
    private readonly PadCare padCare = new();
    private PadPage padPage = null!;
    private Core.LogFile? log;
    private OwnLog? logger;
    private OwnLog.Traces? traces;
    private ManualPage manualPage = null!;
    private SmallerWork? smaller;
    private uint went; // Buttons that Godot reported as pressed since the last picture, one bit each.
    private Home home = null!;
    private DetailsPage details = null!;
    private MenuPage menu = null!;
    private ImportPage import = null!;
    private OptionsPage options = null!;
    private GameTrailers trailers = null!;
    private AchievementWork achievements = null!;
    private AchievementScreen achievementScreen = null!;
    private IdleScreen idle = null!;
    private StartScreen startScreen = null!;
    private WorldScreen worldScreen = null!;
    private AppsPage apps = null!;
    private Task<(string Folder, string Program)?>? discord; // Null: nobody looks for it.
    private long? hiddenSince; // Discord has closed its window and goes on beside the clock of Windows.
    private Task<string?>? browser; // Where Edge is. Null: nobody looks for it.
    private string? appTrial;
    private PointerInput? pointer; // Only while a web app runs.
    private GameKeys? sends; // Keys for a game that knows no controller.
    private bool backToApps; // Whatever became of the start, its page is the one that comes back.
    private bool ranApp, wasRunning;
    private readonly StartWatch starts = new();
    private readonly AfterGame afterGame = new();
    private BootScreen? boot; // In the first seconds, and when the player watches it again.
    private IntroPreview introPreview = null!;
    private Look.Fonts fonts = null!;
    private int? idleAfter; // Only for tests: milliseconds instead of the minutes of the player.
    private bool ran; // A game was running in the last picture.
    private int? exitCode; // Of the last game.
    private bool stuck, leaving;
    private bool awaitingReturn, waitingForDraw, firstFrame, interrupted;
    private GameRest? rest;
    private bool listening, measure, overlay, displayProbe, shelfTrial, stop;
    private nint window;
    private WindowDisplay? display;
    private string? lastTitle;
    private StartProbe? startup;
    private KeyPage keys = null!;
    private KeepPage keep = null!;
    private HomePage homePage = null!;
    private Selection? returned;
    private long startAsked;
    private bool unasked; // The start that is wanted goes without a question about the files.
    private PcTurns turns = null!;
    private readonly DiskWake wake = new(TimeProvider.System, DiskWake.Touch);
    private SettingsScreen settingsScreen = null!;
    private ListRoom listRoom = null!;
    private readonly SwapFollower swap = new();
    private Hint pad = Hint.Neutral;
    private readonly GameSwitch game = new();
    private readonly HoldShortcut shortcut = new();
    private readonly PressShow answer = new();
    private readonly ClosedWindow closed = new();
    private const int NeverSeenMs = 30_000; // Some old games hang before their window is ever shown (Max Payne, 2026-12-24).
    private long runs;
    private (AppScreen, IScreen?) answered;
    private GameWindow gameWindow = null!;
    private string? switchProblem;
    private readonly StuckGame stuckGame = new();
    private bool menuOver; // Our menu lay over the game that runs.
    private Task<bool>? retroArch; // Whether its own menu opens with ours.
    private bool hung; // The running game answers nothing after it was held. Until it has the front again.
    private double delay;
    private (long Process, long Drawn)? drawn;

    private void Connection(long device, bool connected)
    {
        desk.Gate.Reset();
        shortcut.Connection((int)device, System.Environment.TickCount64);
        game.Cancel();
        desk.Quick.Interrupt();
        trailers.Order(trailers.Stage.Interrupt());
        desk.Here.Interrupt();
        keys.Interrupt();
        desk.Repeating = default;
        desk.Starting = false;
        menu.Quitting = false; // A controller that is gone has not released its button.
        interrupted = true;
        desk.Hints.Connection((int)device);
        padCare.Connection((int)device);
        if (connected)
        {
            desk.Touch(); // Somebody has just turned it on.
            // Those that are on when Sofaro starts are told as new ones too. There the first press must count.
            if (Engine.GetFramesDrawn() > 30) desk.Gate.Came(System.Environment.TickCount64);
        }
        if (desk.Probe) File.AppendAllText(Path.Combine(desk.Folder, "connections.log"),
            $"{Stopwatch.GetTimestamp()} {device} {connected}\n");
    }

    public override void _Input(InputEvent input)
    {
        if (input is InputEventJoypadButton digital)
            shortcut.Button(digital.Device, digital.ButtonIndex.ToString(), digital.Pressed, System.Environment.TickCount64);
        // A stick that never rests exactly in the middle is no input, and neither is a mouse on a table that shakes.
        if (input is not InputEventJoypadMotion and not InputEventMouseMotion || input is InputEventJoypadMotion stick && Math.Abs(stick.AxisValue) > 0.5 ||
            input is InputEventMouseMotion mouse && mouse.Relative.Length() >= 6) desk.Touch();
        padCare.Input(input, input is InputEventJoypadButton { Pressed: true } or InputEventKey { Pressed: true } || input is InputEventJoypadMotion push && Math.Abs(push.AxisValue) > 0.5);
        // Behind a game only the shortcut listens.
        if (!game.Picture) return;
        switch (input)
        {
            case InputEventKey { Pressed: true } key:
                if (keys.IsOpen && desk.Usable && Focused()) keys.Key(key);
                desk.Hints.Keyboard();
                break;
            case InputEventJoypadButton button:
                if (button.Pressed) went |= ButtonBits.Of((int)button.ButtonIndex);
                HeldButtons.Used(desk, input.Device, button.ButtonIndex.ToString(), button.Pressed ? 1 : 0);
                break;
            case InputEventJoypadMotion motion:
                HeldButtons.Used(desk, input.Device, motion.Axis.ToString(), motion.AxisValue);
                break;
        }
    }

    private long lastProcess, lastDraw;

    private void PreDraw()
    {
        startup?.Step("draw");
        if (!waitingForDraw) return;
        waitingForDraw = false;
        startup?.Mark("predraw");
    }

    private void PostDraw()
    {
        var now = Stopwatch.GetTimestamp();
        startup?.Frame(now, desk.Row.HomeBound, desk.Usable);
        if (firstFrame) desk.Traces.Switch("frame", "", now);
        firstFrame = false;
        // Every picture during a game, with the side it was drawn for.
        if (game.State != SwitchState.Off) desk.Traces.Switch("draw", game.State.ToString(), now);
        desk.Traces.Details(details.Title, now);
        if (desk.Displayed != null && desk.Measures != null)
        {
            // Sofaro on top of the running game is neither drawing behind it nor the return.
            if (awaitingReturn && game.State != SwitchState.Sofaro)
            {
                bool playing = desk.Flow.State is LaunchState.Running or LaunchState.Recovered;
                desk.Measures.GameFrame(playing, desk.Displayed.Game);
                awaitingReturn = playing;
            }
            if (shelfTrial && desk.Screen == AppScreen.Shelf)
                desk.Measures.Draw(now, desk.List.Count, desk.Usable, desk.Row.CoverBytes, Look.CoverBudget, desk.Row.Size.X, desk.Row.Size.Y, desk.Row.PlaceholderBytes);
            else desk.Measures.Draw(now, desk.List.Count, desk.Usable);
        }
        if (displayProbe) desk.Traces.Gap("FramePostDraw", ref lastDraw, now);
        if (drawn is { } previous)
            File.AppendAllText(Path.Combine(desk.Folder, "reaction.csv"), $"{previous.Process},{previous.Drawn},{now}\n");
        drawn = desk.Moved is long process ? (process, now) : null;
        desk.Moved = null;
    }

    public override void _Ready()
    {
        long ready = Stopwatch.GetTimestamp();
        // Before anything is opened: the watcher of another Sofaro, or a start that hands over to another renderer.
        if (RendererRun.Watched())
        {
            Leave();
            return;
        }
        var args = RendererArguments.Others(RendererRun.User);
        measure = args.Contains("--measure-overlay");
        desk.Probe = args.Contains("--probe");
        displayProbe = args.Contains("--display-probe");
        var folder = args.FirstOrDefault(a => a.StartsWith("--profile="))?["--profile=".Length..]
            ?? OS.GetUserDataDir();
        desk.Folder = folder;
        log = new(Path.Combine(folder, "logs"));
        OS.AddLogger(logger = new(log));
        Trace.Listeners.Add(traces = new OwnLog.Traces(log));
        desk.Store = new(folder, TimeProvider.System);
        desk.Renderer = new(folder, desk.Settings, desk.Probe);
        if (desk.Renderer.Leaves)
        {
            Leave();
            return;
        }
        desk.Games = new(folder, search: !desk.Probe || args.Contains("--search"), lookUp: !desk.Probe || args.Contains("--online"), desk.Probe,
            desk.Probe ? args.FirstOrDefault(a => a.StartsWith("--progress="))?["--progress=".Length..] : null,
            drive: desk.Probe ? args.FirstOrDefault(a => a.StartsWith("--drive="))?["--drive=".Length..] : null, hidden: desk.Settings.HiddenLaunchers, own: desk.Settings.GameFolders, left: desk.Settings.LeftFolders);
        if (desk.Probe) desk.Playnite = args.FirstOrDefault(a => a.StartsWith("--playnite="))?["--playnite=".Length..];
        desk.Files = new(TimeProvider.System, desk.Games.Problem);
        if (desk.Probe)
        {
            startup = new(folder, ready, Traces.GpuMemory);
            waitingForDraw = true;
            RenderingServer.FramePreDraw += PreDraw;
        }
        // Asked now and read with the first picture, so it costs the start nothing.
        if (OperatingSystem.IsWindows()) safe = System.Threading.Tasks.Task.Run(() => desk.Probe ? args.Contains("--safe-start") : PadWatch.AsksForSafeStart());
        desk.GameNeeded = pause.LetGo;
        Input.JoyConnectionChanged += Connection;
        listening = true;
        if (desk.Probe)
            File.WriteAllText(Path.Combine(desk.Folder, "renderer.txt"),
                $"Renderer {RenderingServer.GetCurrentRenderingMethod()}, driver {RenderingServer.GetCurrentRenderingDriverName()}");
        if (displayProbe) desk.Traces.Display($"QPC frequency {Stopwatch.Frequency}");
        if (desk.Probe || displayProbe) RenderingServer.FramePostDraw += PostDraw;
        Look.Use(desk.Settings);
        window = (nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);
        if (OperatingSystem.IsWindows()) pads = new(() => WindowFocus.InFront(window));
        gameWindow = new(window);
        // The variable is for comparing in test runs.
        if (OperatingSystem.IsWindows() && !(desk.Probe && System.Environment.GetEnvironmentVariable("SOFARO_REST") == "0")) rest = new(new OwnMemory());
        if (desk.Probe) desk.Traces.Open();
        if (OperatingSystem.IsWindows() && GetWindow().Mode == Window.ModeEnum.Fullscreen)
            display = new WindowDisplay(window, line => GD.Print(line), desk.Probe, displayProbe ? desk.Traces.Display : null, renews: Look.Compatibility);
        fonts = new Look.Fonts();
        startup?.Mark("fonts");
        shelfTrial = desk.Probe && args.Contains("--shelf-trial");
        var covers = new Covers(folder, id => desk.Games.View.Covers(id));
        startup?.Mark("covers");
        desk.HasWorlds = !desk.Probe || args.Contains("--worlds");
        desk.Row = new CaseRow(this, fonts, covers, new(new(folder), () => desk.Games.View.Imported ? () => LumenJob.Find(desk.Playnite)?.Models() : null, () => desk.SafeStart, () => desk.Settings.OwnModels), i => desk.List[i], shelfTrial, startup);
        desk.Row.Stage.Scenes = new(folder, id => (desk.Games.View.Pictures(id), desk.Settings.LookUpGames && desk.Games.MayLookUp));
        startup?.Mark("cases");
        worldScreen = new WorldScreen(this, fonts);
        var artScreen = new ArtScreen(this, fonts);
        var welcomeScreen = new WelcomeScreen(this, fonts);
        // Home draws clock and hints for them too, so it lies above.
        settingsScreen = new SettingsScreen(this, fonts);
        introPreview = new(this);
        listRoom = new(desk);
        var padScreen = new PadScreen(this, fonts);
        manualPage = new(desk, new ManualScreen(this, fonts));
        keys = desk.Keys = new(desk, new KeyBoardScreen(this, fonts));
        var quickScreen = new QuickScreen(this, fonts);
        achievementScreen = new(this, fonts); // Can lie over the menu of a game.
        keep = new(desk, new QuickScreen(this, fonts, clear: true));
        // An automatic run must never turn the PC off. Quick has already traced the order.
        // Only the exported program without any switch can turn the PC off. Every test and every start from the editor only pretends.
        PowerJob power = new(args.Length == 0 && !OS.HasFeature("editor") ? new WindowsPower() : new PowerLog(_ => { }));
        // The same rule for the screen, HDR and the sound output of a game.
        if (args.Length == 0 && !OS.HasFeature("editor") && OperatingSystem.IsWindows()) desk.Pc = new WindowsPc();
        desk.CanPause = pause.Works;
        // The pretended PC has a note of its own, or it would take the real one for done.
        turns = new(new(desk.Pc, Path.Combine(folder, desk.Pc is PcStandIn ? "stand-in-" + PcForGame.FileName : PcForGame.FileName), line => GD.Print(line)), TimeProvider.System);
        VolumeControl? volume = OperatingSystem.IsWindows() ? new(new WindowsVolume()) : null;
        // Never in a test run: the screen would stay darker.
        VolumeControl? light = OperatingSystem.IsWindows() && !desk.Probe ? new(new MonitorLight(window), again: VolumeControl.OnceMs) : null;
        trailers = new(desk, this, fonts);
        desk.TrailerOpen = () => trailers.Stage.State != TrailerState.Closed;
        idle = new(desk, this, fonts);
        if (desk.Probe && int.TryParse(args.FirstOrDefault(a => a.StartsWith("--idle-after="))?["--idle-after=".Length..], out int after)) idleAfter = after;
        home = new Home(this, fonts);
        homePage = desk.Home = new(desk, home, keys);
        desk.OpenDetails = at => details.Enter(at);
        achievements = new(desk);
        var updates = new UpdateWork(desk);
        details = new(desk, new Details(this, fonts), new Chapters(this, fonts), trailers, achievements, new(desk, achievements, achievementScreen), updates);
        startScreen = new(this, fonts);
        import = new(desk);
        var names = new NamesPage(desk, keys);
        padPage = new(desk, padScreen, padCare.Batteries, desk.Probe ? args.FirstOrDefault(a => a.StartsWith("--pads-trial="))?["--pads-trial=".Length..] : null);
        var welcome = new WelcomePage(desk, welcomeScreen);
        var news = new NewsPage(desk);
        var settings = new SettingsPage(desk, settingsScreen, trailers, import, names, padPage, welcome, keys, news);
        menu = new(desk, quickScreen, settings, power, volume, light, new(desk, achievements, achievementScreen), window, tracker.EndWait, () => tracker.Itself);
        options = new(desk, new SavesPage(desk), names, keys, manualPage, updates, smaller = new(desk), new ModsPage(desk, keys), new ManualWork(desk), new PadKeysPage(desk));
        desk.OpenOptions = options.Enter;
        desk.OpenNames = options.EnterNames;
        versions = new(desk, game => chosen = game);
        desk.Add(homePage, AppScreen.Home, AppScreen.Shelf);
        desk.Add(details, AppScreen.Details);
        desk.Add(menu, AppScreen.Menu);
        var worlds = new WorldsPage(desk, worldScreen, keys);
        desk.Add(worlds, AppScreen.Worlds, AppScreen.Consoles);
        apps = new(desk, worldScreen, StartApp);
        desk.Add(apps, AppScreen.Apps);
        // A test run has them only when it brings a page of its own.
        appTrial = desk.Probe ? args.FirstOrDefault(a => a.StartsWith("--apps="))?["--apps=".Length..] : null;
        if (OperatingSystem.IsWindows() && (!desk.Probe || appTrial != null)) browser = Task.Run(EdgeBrowser.Find);
        if (!desk.Probe) discord = Task.Run(() => DiscordProgram.Find());
        desk.Add(settings, AppScreen.Settings);
        desk.Add(options, AppScreen.Options);
        desk.Add(new PlacePage(desk), AppScreen.Places);
        art = new(desk, artScreen);
        desk.OpenArt = art.Enter;
        desk.Add(art, AppScreen.Art);
        desk.Add(new PlayTimePage(desk, new(desk), settings), AppScreen.PlayTime);
        try
        {
            // Preserve the saved scroll and probe contract independently of the 3D pool.
            long waited = desk.Probe ? Stopwatch.GetTimestamp() : 0;
            // The first start shows games.json at once, while the library is filled behind it.
            desk.List = GameList.First(desk.Games.View.Games, desk.Games.View.Library is { FileTaken: false, Games.Length: 0 }, folder, 5, out desk.Warning, desk.Games.View.Resolve);
            // The last import was cut off after its games were saved.
            if (OwedSettings.CatchUp(desk.Store, desk.Games.Saves && desk.Games.View.TookOver)) Look.Use(desk.Settings);
            if (desk.Probe) GD.Print($"Game list after {Stopwatch.GetElapsedTime(waited).TotalMilliseconds:F1} ms, {desk.List.Count} games");
            startup?.Mark("list");
            if (shelfTrial) homePage.OpenShelf();
            desk.Sessions = desk.Games.Sessions;
            homePage.Begin();
            // Saved before anything can ask the internet, so a new player who is cut off here is still one at the next start.
            // Test runs have a new profile every time and see the first pages only when they ask for them.
            bool pages = !desk.Probe || args.Contains("--first-start");
            if (pages) desk.Store.Change(FirstPages.Begin(desk.Settings, desk.Store.Fresh, desk.Games.Saves && desk.List.Count == 0 && desk.Games.View.Library is { FileTaken: false, Games.Length: 0 }));
            if (desk.Store.Fresh) desk.Store.Flush();
            desk.Saves = GameSaves.Create(args, folder, desk.Games.ForSaves, id => desk.Games.View.Resolve(id));
            // Before anything can be backed up: what is owed from the last time begins below.
            if (desk.Saves != null) desk.Saves.Newest = desk.Settings.BackupsKept;
            desk.News = new(desk.Saves == null ? desk.Sessions : new SavingJournal(desk.Sessions, (id, played) =>
            {
                if (!WebApps.Is(id)) desk.Saves.Ended(id, played); // It has no save.
            }));
            desk.News.Happened += (moment, session, _) =>
            {
                if (moment == GameMoment.Ended) exitCode = session.End?.ExitCode;
                if (moment == GameMoment.Front) desk.Touch(); // Nobody counts the presses during a game.
                if (moment == GameMoment.Front && session.Returned != null) desk.Felt(Feel.Return);
                if (moment == GameMoment.Front && session.Returned != null && OperatingSystem.IsWindows())
                {
                    keeper.Returned(System.Environment.TickCount64);
                    touched = WindowFocus.LastInput();
                }
                if (moment == GameMoment.Front && !WebApps.Is(session.GameId)) achievements.Played(session);
                if (moment == GameMoment.Front) afterGame.Ended(desk.Games.View.Resolve(session.GameId), session, System.Environment.TickCount64);
                if (moment == GameMoment.Starts) afterGame.Forget();
                if (moment == GameMoment.Runs)
                {
                    var runs = desk.List.GameOf(desk.Games.View.Resolve(session.GameId));
                    fullFrame.Started(System.Environment.TickCount64, runs != null && desk.Games.IsEmulated(runs), openGl: runs != null && desk.Games.DrawsWithOpenGl(runs));
                }
                else fullFrame.Stop();
            };
            desk.Flow = new LaunchController(tracker, desk.News, TimeProvider.System) { Profile = desk.Games.Profiles.Active.Id is { Length: > 0 } plays ? plays : null };
            desk.Flow.Recover();
            desk.Sound = new(desk, this, silent: desk.Probe);
            desk.Saves?.Begin();
            // Before the main menu asks for its first model.
            SafeStart();
            if (desk.HasWorlds && desk.Settings.StartWith == StartPlace.MainMenu)
            {
                worlds.Begin();
                desk.Show(AppScreen.Worlds);
            }
            if (displayProbe) AddChild(new ProbeFrame());
            bool first = pages && FirstPages.Wanted(desk.Settings);
            if (first) welcome.Begin();
            if (!desk.Probe || args.Contains("--news"))
            {
                if (desk.Flow.State == LaunchState.Browsing) news.Begin(first || desk.Store.Fresh);
            }
            // Last, so it lies over everything. Not when a game is still running, and in a test only when it is asked for.
            if (desk.Settings.Intro != Intro.Off && desk.Flow.State == LaunchState.Browsing && (!desk.Probe || args.Contains("--boot"))) 
                Boot();
            desk.WatchIntro = () =>
            {
                if (boot == null && desk.Settings.Intro != Intro.Off) Boot();
            };
            startup?.Mark("recover");
            if (desk.Probe) desk.Measures = new(folder, () => (
                (long)Performance.GetMonitor(Performance.Monitor.RenderTextureMemUsed),
                (long)Performance.GetMonitor(Performance.Monitor.ObjectCount)), Traces.GpuMemory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            GD.PushError($"The start failed: {e}");
            stuck = true;
            home.Stuck = true;
            home.Select("Cannot open the game list", 0, 0);
            desk.Renderer.Trouble();
        }
    }

    private void Boot()
    {
        boot = new(this, fonts, desk.Settings.Intro, still: desk.Settings.ReducedMotion || desk.SafeStart, desk.Settings.Sounds == Loudness.Off ? null : Sound.Decibels(desk.Settings.Sounds), silent: desk.Probe);
        desk.Booting = true;
    }

    // Nothing was opened yet, so closing has nothing to do.
    private void Leave()
    {
        SetProcess(false);
        SetProcessInput(false);
        GetTree().Quit();
    }

    public override void _ExitTree()
    {
        pause.Dispose(); // First of all: the rest can take seconds.
        menu?.Forget();
        desk.Renderer?.Closing();
        RenderingServer.RenderLoopEnabled = true;
        desk.Store?.Flush();
        if (overlay) SetOverlay(false);
        if (listening) Input.JoyConnectionChanged -= Connection;
        if (listening && (desk.Probe || displayProbe)) RenderingServer.FramePostDraw -= PostDraw;
        if (listening && startup != null) RenderingServer.FramePreDraw -= PreDraw;
        startup?.Dispose();
        desk.Measures?.Dispose();
        desk.Saves?.Dispose(); // Before the library it asks.
        trailers?.Dispose();
        achievements?.Dispose();
        discordStatus?.Dispose();
        achievementScreen?.End(); details?.End();
        desk.Sound?.Dispose();
        idle?.Dispose();
        homePage?.Dispose();
        smaller?.Dispose(); // Before the library it tells.
        desk.Games?.Dispose();
        desk.Traces.Dispose();
        if (OperatingSystem.IsWindows()) pointer?.Dispose(); // Nothing may stay pressed.
        if (OperatingSystem.IsWindows()) sends?.Dispose();
        desk.Row?.Dispose();
        art?.Dispose();
        manualPage?.Dispose();
        tracker.Dispose();
        awake.Dispose();
        turns?.Close(NoGame || toBegin != null);
        pads?.Dispose();
        desk.Logos.Dispose();
        // Everything above can still have something to say.
        if (logger != null) OS.RemoveLogger(logger);
        if (traces != null) Trace.Listeners.Remove(traces);
        log?.Dispose();
        // Everything is saved and closed. Always the last lines, see OwnEnd.
        desk.Renderer?.StartNext();
        if (!OS.HasFeature("editor") && desk.Renderer?.Modern != true) OwnEnd.Now(0);
        OwnEnd.Finalizers(TimeSpan.FromSeconds(2));
    }

    private void SetOverlay(bool enabled)
    {
        if (overlay == enabled) return;
        if (!WindowFocus.Topmost(window, enabled) && enabled) return;
        overlay = enabled;
        Listen(Focused());
    }

    // An emulator that has lost its full screen right after the start.
    private readonly FullFrame fullFrame = new();
    private void Fill()
    {
        fullFrame.Seen(System.Environment.TickCount64, game.State == SwitchState.Game);
        if (!fullFrame.Watches || !OperatingSystem.IsWindows() || game.State != SwitchState.Game || gameWindow.InFront is not (not 0 and var front)) return;
        var (box, screen) = FullWindow.Look(front);
        if (fullFrame.Hangs(box, screen, () => FullWindow.CanGrow(front))) GD.Print($"The window of the game hangs over the screen, so its size stays: {FullWindow.Fill(front, screen, more: 2)}");
        if (fullFrame.Tick(System.Environment.TickCount64, box, screen)) GD.Print($"The game shrank to {box!.Value.Width} x {box.Value.Height}, made as large as the screen: {FullWindow.Fill(front, screen)}");
    }

    // After a game over Steam Link Steam puts itself in front, a moment after Sofaro was there.
    private readonly FrontKeeper keeper = new();
    private uint touched;
    private void StayInFront()
    {
        if (!keeper.Watches || !OperatingSystem.IsWindows()) return;
        if (desk.Flow.State != LaunchState.Browsing) keeper.Stop();
        uint last = WindowFocus.LastInput();
        bool back = keeper.Tick(System.Environment.TickCount64, WindowFocus.FrontProgram(window), last != touched || Input.IsAnythingPressed());
        if (keeper.Note is { } note) GD.Print(note);
        if (!back) return;
        GD.Print($"Sofaro comes back to the front: {WindowFocus.BringToFront(window)}");
        touched = WindowFocus.LastInput(); // The call itself can count as one.
    }

    // Godot also says yes when Windows refused to bring Sofaro to the front, for example after a restart during
    // a game. Then nobody would ask for the front window again and the controller would do nothing.
    private bool Focused() => DisplayServer.WindowIsFocused() && (!OperatingSystem.IsWindows() || WindowFocus.InFront(window));

    // The only place that lets a controller through while another window is in front. It closes only once
    // Sofaro is focused: Godot would miss the release of a held button and then swallow its next press.
    private void Listen(bool focused)
    {
        bool open = overlay || game.State != SwitchState.Off;
        if (open || focused) Input.IgnoreJoypadOnUnfocusedApplication = !open;
    }

    private const int SleepHoldMs = 1_000;

    private Sofaro.Integrations.Local.DiscordStatus? discordStatus;

    // Never in a test run: the friends of the player would see it.
    private void Discord()
    {
        if (SettingsMenu.DiscordApplication == "" || desk.Probe) return;
        var game = desk.Settings.Discord && desk.App == null && desk.Flow is { Playing: { } playing, Since: { } since } && desk.Games.View.Resolve(playing.Game) is var id
            ? new Sofaro.Integrations.Local.DiscordGame(desk.Games.View.Title(id), Consoles.Shown(playing.Console is { Length: > 0 } console ? console : Consoles.Pc), since) : null;
        if (game != null) discordStatus ??= new(SettingsMenu.DiscordApplication);
        discordStatus?.Show(game);
    }

    private VersionPage versions = null!;
    private string? chosen; // The game for which the player has just chosen a console.

    private void AskForStart()
    {
        // Only emulated games are asked about from home: it takes a moment, and their emulator can lack something.
        unasked = desk.Screen != AppScreen.Details && !desk.List.Current.Offline && desk.Games.UpToDate && !desk.Games.IsEmulated(desk.List.Current) && trailers.NoneOpen;
        if (!unasked) desk.Files.Ask(desk.List.Current);
        desk.Starting = true;
        desk.Warning = null; // It belongs to what was before, and would hide the reasons of this start.
    }

    // One decision per frame, after the end of the game has been noticed. The end always wins.
    private void Switch(bool focused, Buttons buttons)
    {
        Listen(focused);
        long now = System.Environment.TickCount64;
        // Without a game the same two buttons lead to sleep. They are held longer for that, and only on a page of games: nothing may be lost by it.
        bool rests = game.State == SwitchState.Off && focused && desk.Flow.State == LaunchState.Browsing && !idle.Open && boot == null &&
            (OnlyHome || desk.Screen == AppScreen.Shelf && desk.Layer == null && !keys.IsOpen && !desk.Starting);
        // Over an app anything can come to the front, and the pointer is no use there. The way to Sofaro stays open.
        bool aside = desk.App != null && game.State == SwitchState.Unknown && desk.Flow.State is LaunchState.Running or LaunchState.Recovered;
        bool fired = shortcut.Frame(now, game.Armed || rests || aside, rests ? Math.Max(desk.Settings.HoldMs, SleepHoldMs) : desk.Settings.HoldMs);
        if (fired && rests)
        {
            desk.Show(AppScreen.Menu);
            desk.Quick.Choose(QuickItem.Sleep);
            desk.Felt(Feel.Accept);
            return;
        }
        if (fired && aside) WindowFocus.BringToFront(window);
        var before = game.State;
        if (desk.Flow.State is not (LaunchState.Running or LaunchState.Recovered))
        {
            pause.Tick(now, false, [], () => []);
            if (before == SwitchState.Off) return;
            (guard, mayPause, hung) = (null, null, false);
            if (menuOver && desk.App == null && !desk.Settings.RetroArchTold && desk.List.Count > 0 && desk.Games.Checked(desk.List.Current).Executable is var program && RetroArchNote.Is(program)) retroArch = desk.Games.RetroArchOpensToo(program);
            menuOver = false;
            stuckGame.Stop();
            game.End();
            gameWindow.Forget();
            Moved();
            return;
        }
        if (before == SwitchState.Off)
        {
            game.Start(now, desk.Flow.Found);
            runs = now;
            // The list shows the last saved selection. Resume must stand under the game that is running.
            // An app stands in no list. Its own page comes when it has ended.
            if (desk.Flow.Found && desk.App == null) Return(desk.Flow.Playing!);
            HeldButtons.Again(shortcut, now);
            Moved();
            Listen(focused);
        }
        if (fired)
        {
            // Nothing else is read behind a game, so the hints learn here which controller is in use.
            using var pad = Input.GetJoyInfo(shortcut.Device);
            int maker = pad.TryGetValue("vendor_id", out var vendor) ? vendor.AsInt32() : 0;
            desk.Hints.Use(maker, pad.ContainsKey("xinput_index"));
            desk.Traces.Switch("fired", $"{maker}|{desk.Hints.Current}");
            // Now or never: in the next moment Sofaro lies over it.
            if (game.State == SwitchState.Game) menu.Take();
        }
        // It closed its window and stays as a process. To the player it is over, so the menu says it and leads to its end.
        bool hidden = closed.Closed;
        if (closed.Tick(now, game.State == SwitchState.Sofaro && !tracker.Waiting && !pause.Held, () => gameWindow.Gone(desk.Flow.Live, desk.Flow.Found || now - runs > NeverSeenMs)))
        {
            desk.Traces.Switch("window closed");
            desk.Quick.Choose(QuickItem.QuitGame, from: QuickItem.Resume);
        }
        else if (hidden && !closed.Closed) desk.Quick.Choose(QuickItem.Resume, from: QuickItem.QuitGame); // It is back.
        bool unanswered = game.NoAnswer, fetch = game.State == SwitchState.Game && stuckGame.Tick(now, () => gameWindow.Hung(desk.Flow.Live));
        if (fetch)
        {
            hung = true;
            desk.Traces.Switch("stuck");
            GD.Print("The game answers nothing after it was held.");
        }
        // The launch flow ignores all buttons during a game, so the quick menu has its own gate.
        bool confirm = menu.Press(now, focused && game.State == SwitchState.Sofaro, buttons);
        before = game.State;
        int attempt = game.Attempt;
        var request = game.Tick(now, gameWindow.Foreground(desk.Flow.Live), fired || fetch, confirm, buttons.Released);
        if (game.Attempt != attempt && game.Attempt != 0)
        {
            desk.Traces.Switch("attempt", game.Attempt.ToString());
            GD.Print(game.Attempt < 0 ? "switch to Sofaro refused" : $"switch to Sofaro, attempt {game.Attempt}");
        }
        if (game.NoAnswer && !unanswered) desk.Traces.Switch("unanswered");
        if (game.State != before) Moved();
        switch (request)
        {
            case SwitchRequest.SofaroToFront:
                long call0 = Stopwatch.GetTimestamp();
                var front = WindowFocus.BringToFront(window);
                desk.Traces.Switch("sofaro", FormattableString.Invariant($"{front} activate={Stopwatch.GetElapsedTime(call0).TotalMilliseconds:F1}ms"));
                break;
            case SwitchRequest.GameToFront:
                desk.Traces.Switch("back");
                pause.LetGo(); // It could not come to the front.
                var call = gameWindow.BringToFront(desk.Flow.Live);
                switchProblem = call == null ? "Game window not found" : null;
                if (call == null) game.NotFound();
                desk.Traces.Switch("game", call ?? "not found");
                break;
        }

        bool still = pause.Held, over = game is { State: SwitchState.Sofaro, Asked: true } && desk.App == null;
        // Once for each menu: the library is not searched in every picture.
        if (!over) mayPause = null;
        else mayPause ??= (desk.Flow.Playing is { } played ? desk.Games.Pauses(played.Game) : null) ?? desk.Settings.PauseGames;
        // Looked at from the first picture of the menu on, so a game that is quick is held as soon as before. Also without a pause: the menu has to be seen.
        bool settled = pause.Held; // Another of its programs may have ended meanwhile.
        if (!over) gameWindow.Unsettled();
        else if (!pause.Held) settled = gameWindow.Settled(now, mayPause == true);
        pause.Tick(now, over && mayPause == true && !hung, desk.Flow.Live, () =>
            // Without a window it is still loading, or it is just ending and writes its save. One that is still leaving the full screen is asked again a moment later.
            !tracker.Waiting && desk.Flow.LiveGame is { } running && MayStand() && !gameWindow.Gone(desk.Flow.Live, longer: true) && settled ? GameClose.OfGame(running, desk.Flow.Live, tracker.Itself) : []);
        if (pause.Held) stuckGame.Held();
        menuOver |= over;
        if (pause.Held != still) desk.Traces.Switch(pause.Held ? "held" : "goes on");

        // Looked up once for each game, and only when the player wants it. An emulator has no guard, and its folder can hold thousands of games.
        bool MayStand()
        {
            if (desk.Flow.Playing is not { } playing || desk.Flow.LiveGame is not { } running) return false;
            if (guard?.Game != playing.Game)
                guard = (playing.Game, desk.Games.IsEmulated(running) ? System.Threading.Tasks.Task.FromResult(false) : System.Threading.Tasks.Task.Run(() => AntiCheat.Perhaps(running.InstallFolder, default)));
            return guard.Value.Guarded is { IsCompletedSuccessfully: true, Result: false };
        }

        void Moved()
        {
            shortcut.Cancel();
            if (game.State == SwitchState.Game)
            {
                stuckGame.Back(System.Environment.TickCount64);
                hung = false;
            }
            // Another window can be in front for a moment. That keeps the menu as it is.
            if (game.State != SwitchState.Sofaro && game.State != SwitchState.Unknown)
            {
                desk.Quick.Close();
                menu.Over.End();
                menu.Forget();
            }
            else if (game.State == SwitchState.Sofaro && desk.Quick.View == null)
            {
                // The running game can be missing in the list, for example because it was hidden.
                var title = homePage.Apart is { } own ? own == "" ? "The game" : own : desk.List.Count == 0 ? "The game" : desk.List.Current.Title ?? desk.List.Current.Id;
                menu.Shortcuts(desk.App == null ? desk.Flow.Playing?.Game : null, OperatingSystem.IsWindows() ? sends?.Sends : null);
                desk.Quick.Open(title, rows: menu.Rows);
                if (hung) desk.Quick.Choose(QuickItem.QuitGame, from: QuickItem.Resume);
                if (desk.App == null && desk.Flow.Playing is { } playing) menu.Over.Begin(desk.Games.View.Resolve(playing.Game), title);
            }
            desk.Gate.Reset();
            desk.Repeating = default;
            switchProblem = null;
            firstFrame = game.State == SwitchState.Sofaro;
            desk.Traces.Switch("state", game.State.ToString());
        }
    }

    // Sofaro's own part of a frame. The watcher of a renderer gives it more time than Godot and the graphics driver.
    public override void _Process(double delta)
    {
        desk.Renderer.Busy(true);
        try { Work(delta); }
        finally { desk.Renderer.Busy(false); }
    }

    private void Work(double delta)
    {
        var process = desk.Probe || displayProbe ? Stopwatch.GetTimestamp() : 0;
        if (displayProbe) desk.Traces.Gap("_Process", ref lastProcess, process);
        startup?.Step("process");
        if (stuck)
        {
            Stuck();
            return;
        }
        // Held a little longer it would be the shortcut for sleep.
        if (desk.SafeStart && Engine.GetFramesDrawn() <= 1) HeldButtons.Again(shortcut, System.Environment.TickCount64);
        desk.Flow.Tick();
        // Godot itself does not hold the screen any more (project.godot), or it would stay on all night on home.
        awake.Follow(desk.Flow.State, desk.IdleMs < 600_000 || trailers.Stage.State == TrailerState.Plays);
        desk.News.Tell();
        Discord();
        display?.Poll(desk.Flow.State, menu: game.State == SwitchState.Sofaro);
        var stands = DisplayServer.ScreenGetSize(DisplayServer.WindowGetCurrentScreen());
        desk.Games.StandsOn(stands.X, stands.Y);
        var focused = Focused();
        if (focused || desk.Flow.State is not (LaunchState.ReturnWaiting or LaunchState.Browsing)) SetOverlay(false);
        // An earlier game was found meanwhile: that belongs on home, or on the screen it was started from.
        if (desk.Flow.State != LaunchState.Browsing) keys.Close();
        if (desk.Flow.State != LaunchState.Browsing && desk.Page.Covers && !(desk.Screen == AppScreen.Apps && desk.Flow.State is LaunchState.Returning or LaunchState.ReturnWaiting)) desk.CloseMenu(games: true);
        if (desk.Flow.Restore is { } saved) Return(saved);
        desk.App = desk.Flow.State == LaunchState.Browsing ? null : desk.Flow.Playing is { } plays ? WebApps.Of(plays.Game) : desk.App;
        desk.HasDiscord = discord is { IsCompletedSuccessfully: true, Result: not null };
        desk.HasApps = browser is { IsCompletedSuccessfully: true, Result: not null } && desk.Settings.Apps && !desk.Games.Profiles.Active.Limited;
        desk.Files.Poll();
        var slow = desk.Flow.State == LaunchState.StartSlow;
        if (!slow) stop = false;

        desk.Store.Tick();
        if (GetWindow().ContentScaleFactor != desk.Settings.PictureSize) GetWindow().ContentScaleFactor = desk.Settings.PictureSize;
        // Also what is up again already. Behind another program nothing counts.
        // Until the first picture stands on the screen nobody can know what a button would do. A would start a game unseen.
        if (Engine.GetFramesDrawn() <= 1) pads?.Forget();
        uint fresh = pads?.Take(focused) ?? 0, down = fresh | (focused ? went : 0);
        went = 0;
        var buttons = HeldButtons.Read(focused, slow, swap.Plan, down);
        if (!buttons.Released) desk.Touch();
        swap.Frame(desk.Settings.Pad, buttons.Released);
        // Only after the release, or the next program in front would get a held button.
        menu.Quitting &= focused && desk.Screen == AppScreen.Menu;
        if (menu.Quitting && buttons.Released || desk.Renderer.LeavesNow(buttons.Released)) GetTree().Quit();
        if (starts.Tick(desk.Flow.State, focused, buttons, System.Environment.TickCount64))
        {
            desk.Flow.LetGo();
            if (desk.Flow.State == LaunchState.Browsing) LetGo();
        }
        // The question of a slow start is answered with all four directions on every screen.
        var command = buttons.On(slow ? AppScreen.Shelf : desk.Screen);
        var request = desk.Flow.Screen(focused, true, buttons.Released, overlay);
        // In the same picture, or home would flash up between the app and its page.
        if (backToApps && desk.Flow.State == LaunchState.Browsing)
        {
            backToApps = false;
            desk.Show(desk.HasApps ? AppScreen.Apps : AppScreen.Worlds);
        }
        if (request == FocusRequest.Activate)
            GD.Print($"focus attempt {desk.Flow.FocusAttempt}: {WindowFocus.BringToFront(window)}");
        if (request == FocusRequest.Attention)
        {
            DisplayServer.WindowRequestAttention();
            if (measure) SetOverlay(true);
        }

        if (desk.Renderer.ToFront(focused, desk.Flow.State == LaunchState.Browsing)) WindowFocus.BringToFront(window);
        StayInFront();
        Switch(focused, buttons);
        Point(delta);
        Fill();
        if (OperatingSystem.IsWindows()) (sends ??= new(desk, () => tracker.Itself)).Tick(game.State == SwitchState.Game ? gameWindow.InFront : 0);
        // The press that ends the screensaver does nothing else, and what is held then does nothing either.
        bool asleep = idle.Open;
        if (idle.Tick(focused && desk.Flow.State == LaunchState.Browsing && !desk.Starting && toBegin == null && (desk.Quick.View is null or { Page: QuickPage.List }) && trailers.Stage.State == TrailerState.Closed && !keys.IsOpen && !import.IsOpen && !desk.Here.Asks && !menu.Quitting,
            idleAfter ?? desk.Settings.ScreensaverMinutes * 60_000))
        {
            desk.Release();
            desk.Here.Interrupt();
        }
        bool calms = desk.Gate.Calms(System.Environment.TickCount64);
        if (calms)
        {
            // These read the buttons by themselves.
            desk.Quick.Interrupt();
            menu.Over.Interrupt();
            desk.Here.Interrupt();
            keys.Interrupt();
        }
        var enabled = (focused || overlay) && desk.Flow.Input == InputMode.Enabled && !asleep && !idle.Open && !calms;
        var acceptPressed = false;
        desk.Usable = enabled && desk.Flow.State == LaunchState.Browsing && toBegin == null;
        desk.Here.Read(buttons, process);
        menu.Work(game.State == SwitchState.Sofaro);
        padCare.Tick(focused && game.Picture, desk.Flow.State == LaunchState.Browsing);
        desk.Quick.Pads = padCare.Batteries.Shown;
        if (keys.IsOpen) keys.Read(HeldButtons.Read(false, slow, swap.Plan, down), process);
        bool pressed = desk.Gate.Press(enabled && desk.Screen != AppScreen.Menu && !keys.Blocks, buttons.Released, fresh != 0 && HeldButtons.Only(fresh));
        if (buttons.Released) keys.Released();
        // A press ends the start animation. Only a direction is for home as well.
        if (pressed && boot?.Press(command) == true)
        {
            pressed = false;
            desk.Release();
        }
        if (boot?.Tick(delta, desk.Flow.State == LaunchState.Browsing) == false) (boot, desk.Booting) = (null, false);
        if (!desk.Usable || !command.Repeats || command != desk.Repeating) desk.Repeating = default;
        if (pressed && desk.Usable && command.Repeats)
        {
            desk.Repeating = command;
            delay = desk.Settings.RepeatDelayMs / 1000.0;
        }
        // Any press takes back a start that still waits. A is such a press too, and letting go of it asks for the start anew.
        if (pressed || !desk.Usable) desk.Starting = false;
        if (pressed || (desk.Repeating != default && (delay -= delta) <= 0))
        {
            if (!pressed) delay = .10;
            var before = desk.Place;
            if (trailers.Stage.State != TrailerState.Closed)
            {
                if (pressed && desk.Usable) trailers.Press(command);
            }
            else if (padPage.IsOpen is var testing && desk.Usable && desk.Here.Input(command, process))
            {
                // On the page that tests the controllers a press leads nowhere, and that is right. The one that opened it counts.
                if (!testing) desk.Felt(command, before);
            }
            else if (command.Direction != 0)
            {
                if (slow) stop = command.Direction > 0;
                if (slow) desk.Felt(Feel.Move);
            }
            // Details: "play next" of the main menu, no other page leaves it over.
            else if (command.Accept || command.Back || command.Details && desk.Usable)
            {
                if (!command.Back) acceptPressed = true;
                else desk.Flow.Dismiss();
                desk.Felt(command.Back ? Feel.Back : Feel.Accept);
            }
        }
        if (answered != (desk.Screen, desk.Layer))
        {
            answered = (desk.Screen, desk.Layer);
            answer.Reset();
        }
        Paint.Press((float)answer.Tick(delta, pressed && command.Accept, buttons.Accept), desk.Settings.ReducedMotion);
        // Never start a game with the launch button still down.
        if (desk.Gate.Confirm(desk.Flow.State, enabled, buttons.Released, acceptPressed,
            desk.Flow.State == LaunchState.Browsing && desk.List.Count > 0 ? desk.List.Current.Id : null))
        {
            switch (desk.Flow.State)
            {
                case LaunchState.StartSlow:
                    if (stop)
                    {
                        desk.Flow.StopWaiting();
                        if (desk.Flow.State == LaunchState.Browsing) LetGo();
                    }
                    else desk.Flow.KeepWaiting();
                    break;
                case LaunchState.Browsing:
                    if (desk.List.Count == 0 ||
                        // Not again when the player starts it in spite of a warning: the console is chosen already.
                        desk.HeldNow == null && desk.Why.Warned?.Game != desk.List.Current.Id && versions.Enter(desk.List.Current)) break;
                    AskForStart();
                    break;
                default:
                    desk.Flow.Dismiss();
                    break;
            }
        }
        // The console was chosen with A too, and no game starts while that is still held.
        if (chosen != null && buttons.Released)
        {
            if (desk.Usable && desk.List.Count > 0 && desk.List.Current.Id == chosen) AskForStart();
            chosen = null;
        }
        // A disk that does not answer in time never holds up a start.
        // And a correction that was just made belongs to this start: the list shows it as soon as it is saved.
        if (!desk.Starting)
        {
            startAsked = System.Environment.TickCount64;
            wake.Forget();
        }
        // The file of a trailer is closed before a game starts. It never holds up a start for longer than this.
        // Last of all the disk is woken, with the program that will really start.
        if (desk.Starting && (unasked || !desk.Files.Waiting && desk.Games.UpToDate && (trailers.NoneOpen || System.Environment.TickCount64 - startAsked > trailers.LongestClose)) &&
            wake.Ready(desk.Games.Checked(desk.List.Current)))
        {
            desk.Starting = false;
            // Without an answer in time the game counts as present, whatever an older answer said. Only a game on a drive that
            // was not there needs one.
            var problem = desk.Files.Pending ? null : desk.Files.Problem;
            if (unasked || (problem == null ? !desk.Files.Pending || !desk.List.Current.Offline : problem.MayRun && desk.Why.Warned == (desk.List.Current.Id, problem.Text))) Launch();
            else
            {
                desk.Felt(Feel.Refused);
                desk.Why.Away = desk.List.Current.Offline && (problem == null || problem == StartProblem.NotFound) ? desk.List.Current.Id : null;
                if (problem?.MayRun == true) desk.Why.Warned = (desk.List.Current.Id, problem.Text);
                // Only there is room for the reason.
                if (desk.Screen != AppScreen.Details) details.Enter(0);
            }
        }
        if (toBegin != null) Begin();
        turns.Tick(NoGame);
        trailers.Tick(desk.Usable && focused);
        desk.Sound.Tick(delta, focused);
        details.Cover();
        // After the first picture, and never while a start is waiting for its answer.
        desk.Offered.Tick(System.Environment.TickCount64, new(desk.Games.HasPlaynite(desk.Playnite), desk.Games.View.Imported, desk.Settings.OfferImport, desk.Games.Saves, desk.Games.Searching, desk.Games.View.Library.Games.Length,
            import.IsOpen || desk.Games.Lumen(desk.Playnite) is { Busy.IsCompleted: false }, focused && desk.Flow.State == LaunchState.Browsing));
        desk.Games.Watch(desk.Settings.WatchForGames, desk.Flow.State == LaunchState.Browsing && !desk.Starting && toBegin == null, focused);
        if (Engine.GetFramesDrawn() > 1 && desk.Games.Poll(desk.Flow.State == LaunchState.Browsing && !desk.Starting && toBegin == null, desk.Settings.LookUpGames && desk.Offered.InternetMayBegin && !(trailers.Stage.State != TrailerState.Closed && trailers.Stage.Kind == TrailerKind.Steam), desk.Settings.Trailers == TrailerMode.Files && trailers.Stage.State == TrailerState.Closed, desk.Row.Retry)) Imported();
        if (desk.Flow.State == LaunchState.Browsing) desk.Games.Names?.Poll(desk.Games.View, LastSessions);
        else calmSince = System.Environment.TickCount64;
        achievements.Tick();
        smaller!.Tick();
        keep.Work();
        desk.Seen = focused && !idle.Open && desk.IdleMs < 180_000;
        desk.Page.Tick();
        desk.Logos.Tick(desk.Settings.GameLogos && desk.Flow.State == LaunchState.Browsing && desk.Screen is AppScreen.Home or AppScreen.Shelf or AppScreen.Details or AppScreen.Art && desk.List.Count > 0
            ? desk.Games.Logo(desk.List.Current.Id, desk.Settings.LookUpGames) : null, System.Environment.TickCount64);
        if (desk.Flow.State == LaunchState.Browsing && desk.Screen is AppScreen.Home or AppScreen.Shelf or AppScreen.Details && desk.List.Count > 0 && desk.Games.FindCover(desk.List.Current.Id, desk.Settings.LookUpGames) is { } covered)
            desk.Row.Retry(covered);
        desk.Layer?.Tick();
        // Also after the settings were closed in the middle of an import.
        if (desk.Screen != AppScreen.Settings && desk.Games.Lumen(desk.Playnite) is { Working: true }) import.Poll();
        // A start from a page that covers home: often this picture is the only one until the game is there.
        if (desk.Flow.State is LaunchState.Launching or LaunchState.StartSlow && desk.Page.Covers) desk.CloseMenu(games: true);
        listRoom.Leave();
        desk.Games.Hide(desk.Settings.HiddenLaunchers);
        desk.Games.Use(desk.Settings.GameFolders, desk.Settings.LeftFolders);
        homePage.DrawList();
        DrawStatus();
        // While the settings are open other numbers pass by, for example 5 on the way from All. It counts once they are closed.
        if (desk.Saves != null && desk.Screen != AppScreen.Settings) desk.Saves.Newest = desk.Settings.BackupsKept;
        // An app has no save, so the backup of the game before it goes on.
        bool inGame = desk.App == null && (toBegin != null || desk.Flow.State is not (LaunchState.Browsing or LaunchState.StartFailed or LaunchState.AlreadyRunning));
        desk.Saves?.Playing(inGame);
        desk.Games.Mods.Playing(inGame);
        if (retroArch is { IsCompleted: true } looked && desk.Flow.State == LaunchState.Browsing)
        {
            retroArch = null;
            // Once, and not again. A game that ended at once has something more important to say.
            if (looked is { IsCompletedSuccessfully: true, Result: true } && desk.List.Count > 0 && desk.Why.Ended == null)
            {
                desk.Why.Ended = (desk.List.Current.Id, RetroArchNote.Text);
                desk.Store.Change(desk.Settings with { RetroArchTold = true });
            }
        }
        bool running = desk.Flow.State is LaunchState.Running or LaunchState.Recovered;
        if (running && desk.Probe) awaitingReturn = true;
        if (running) (ran, ranApp, wasRunning) = (desk.App == null && desk.Flow.State == LaunchState.Running, desk.App != null, true);
        else if (wasRunning)
        {
            if (ran) desk.Why.Ended = !menu.Closing && desk.List.Count > 0 &&
                PlayTexts.EndedAtOnce(desk.Games.IsEmulated(desk.List.Current), desk.List.Current.Console, exitCode, desk.Flow.Ran ?? TimeSpan.MaxValue) is { } text ? (desk.List.Current.Id, text) : null;
            else if (ranApp && !menu.Closing && WebApps.EndedAtOnce(desk.Flow.Ran) && desk.Flow.LastApp != WebApps.IdOf(WebApps.Discord)) desk.Warning = "The app closed right after it had opened. Edge may be updating itself. Try it again in a moment";
            (ran, ranApp, wasRunning, menu.Closing) = (false, false, false, false);
        }
        // The one value that decides whether anything is drawn.
        // A game can be found after Switch in the same frame. Nothing is drawn until Switch has seen it.
        bool picture = game.Picture && !(running && game.State == SwitchState.Off);
        rest?.Tick(picture, System.Environment.TickCount64);
        if (RenderingServer.RenderLoopEnabled != picture) RenderingServer.RenderLoopEnabled = picture;
        desk.Renderer.Frame(!picture, desk.Flow.State != LaunchState.Browsing);
        if (!picture) homePage.Rest();
        desk.Row.SetPlaying(!picture, homePage.Apart != null ? 0 : desk.List.Count);
        startup?.Play(Stopwatch.GetTimestamp(), !RenderingServer.RenderLoopEnabled);
        desk.Row.Tick((float)delta, !picture || idle.Open || desk.Page.Covers || desk.Here.Covers || (desk.Screen == AppScreen.Shelf && (!focused || interrupted)),
            // Safe start leaves the room as it is: a driver that makes trouble gets nothing new to do.
            desk.Seen && !desk.SafeStart && !trailers.Stage.OnStage, !desk.Settings.ReducedMotion && !running);
        interrupted = false;
        settingsScreen.Tick((float)delta);
        if (desk.Traces.On) desk.Traces.Screen(game.State == SwitchState.Sofaro ? menu.Over.IsOpen ? menu.Over.Trace : $"Quick,{desk.Quick.View?.Trace ?? ""}" : boot != null ? boot.Trace : idle.Open ? idle.Trace : keys.IsOpen ? keys.Trace : desk.Here.Trace);
    }

    // The folder with the data could not be opened. Nothing else may run then, only the way out.
    private void Stuck()
    {
        var focused = Focused();
        uint fresh = pads?.Take(focused) ?? 0, down = fresh | (focused ? went : 0);
        went = 0;
        var buttons = HeldButtons.Read(focused, false, desk.Settings.Pad, down);
        home.Update(LaunchState.StartFailed, "Another program may hold its files. Close Sofaro and start it again.", Keys.Shown(desk.Settings.Symbols, desk.Hints.Current), desk.Settings.SwapConfirm, false);
        leaving |= desk.Gate.Press(focused, buttons.Released, fresh != 0 && HeldButtons.Only(fresh)) && buttons.Back;
        // Only after the release, or the next program in front would get a held button.
        if (leaving && buttons.Released) GetTree().Quit();
    }

    // What the player has to know then: nothing was closed.
    private void LetGo()
    {
        desk.Release();
        desk.Felt(Feel.Back);
        if (desk.List.Count > 0) desk.Why.Ended = (desk.List.Current.Id, "Sofaro stopped waiting. If the game still opens, its time is not counted and its save is not backed up.");
    }

    private System.Threading.Tasks.Task<bool>? safe;

    // Before the first model is asked for.
    private void SafeStart()
    {
        try { desk.SafeStart = safe?.Wait(300) == true && safe.Result; }
        catch (AggregateException) { }
        safe = null;
    }

    // No game runs, and none is being started.
    private bool NoGame => desk.Flow != null && !desk.Flow.Unsure && !desk.Starting && toBegin == null && desk.Flow.State is LaunchState.Browsing or LaunchState.StartFailed or LaunchState.AlreadyRunning;

    // A start that nothing can refuse any more. It only waits for the screen, HDR and the sound of the game.
    private (Game Game, Selection From)? toBegin;

    private void Begin()
    {
        var (start, from) = toBegin!.Value;
        if (!turns.Ready(start.Id, desk.Games.PcOptions(start.Id))) return;
        toBegin = null;
        desk.Games.Starts(start.Id);
        desk.Flow.Launch(start, from);
    }

    // False: not now.
    private bool StartApp(WebApp app)
    {
        if (browser is not { IsCompletedSuccessfully: true, Result: { } program } || desk.Flow.State != LaunchState.Browsing || toBegin != null || !OperatingSystem.IsWindows()) return false;
        if (app == WebApps.Discord) return StartDiscord();
        if (appTrial != null) app = app with { Address = appTrial };
        var start = WebApps.Start(app, program, Path.GetFullPath(desk.Folder));
        try { EdgeBrowser.Prepare(start.InstallFolder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            desk.Warning = "The folder of this app cannot be written to right now.";
            return false;
        }
        Begin(app, start);
        return true;
    }

    private bool StartDiscord()
    {
        // It can have been updated since Sofaro was started. Its old version is gone then.
        if (discord is not { IsCompletedSuccessfully: true, Result: { } found }) return false;
        if (!File.Exists(found.Program) && DiscordProgram.Find() is { } newer) discord = Task.FromResult<(string, string)?>(found = newer);
        Begin(WebApps.Discord, WebApps.Start(found.Folder, found.Program));
        return true;
    }

    private void Begin(WebApp app, Game start)
    {
        hiddenSince = null;
        SetOverlay(false);
        desk.Store.Flush();
        (desk.Warning, desk.Renderer.Note) = (null, null);
        desk.App = app;
        backToApps = desk.HasWorlds;
        apps.Select(start.Id);
        desk.Felt(Feel.Launch);
        desk.Flow.Launch(start, new("apps", "", "", start.Id, 0));
    }

    // A web page knows no controller, so it is a mouse there. Only while a window of this app is in front, never in a program of somebody else.
    private void Point(double delta)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (desk.App == null || desk.Flow.State is not (LaunchState.Running or LaunchState.Recovered))
        {
            pointer?.Dispose();
            pointer = null;
            return;
        }
        // Closing its window only hides it, and a call goes on. To the player it is over.
        if (desk.App == WebApps.Discord && desk.Flow.Since is { } since)
        {
            if (!gameWindow.Gone(desk.Flow.Live, longer: DateTimeOffset.UtcNow - since > TimeSpan.FromSeconds(30))) hiddenSince = null;
            else if (System.Environment.TickCount64 - (hiddenSince ??= System.Environment.TickCount64) > 700)
            {
                desk.Flow.Release();
                return;
            }
        }
        pointer ??= new(one => GameWindow.IsOf(one, desk.Flow.Live), keys: () => System.Threading.Tasks.Task.Run(() =>
        {
            if (OperatingSystem.IsWindows() && !TouchKeyboard.Toggle()) GD.Print("Windows has no keyboard for the screen.");
        }));
        if (!pointer.Tick(game.State == SwitchState.Game ? HeldButtons.Pad(swap.Plan.Swap) : null, delta, DisplayServer.ScreenGetSize(DisplayServer.WindowGetCurrentScreen()).Y)) return;
        menu.Closing = true;
        desk.Traces.Switch("app closed", desk.Flow.LiveGame is { } live ? GameClose.Ask(live, desk.Flow.Live, window).ToString() : "");
    }

    private void Launch()
    {
        // The start that was just checked, for the saves as well: they belong to the emulator that really runs.
        var start = desk.Games.Checked(desk.List.Current);
        // Never while its mods are being moved. Warned: the player has read that a change could not be taken back, and has pressed again.
        if (desk.Games.Mods.Start(start.Id, confirmed: desk.Files.Known(desk.List.Current) is { MayRun: true } told && desk.Why.Warned == (start.Id, told.Text)) is { } moving)
        {
            desk.Felt(Feel.Refused);
            desk.Why.Ended = (start.Id, moving);
            // Looking at the game takes the change back, and there is room for the reason.
            if (desk.Screen != AppScreen.Details) details.Enter(0);
            else desk.Files.Ask(desk.List.Current);
            return;
        }
        if (desk.Saves != null)
        {
            var (allowed, text) = desk.Saves.Start(start, confirmed: desk.HeldNow is { MayRun: true });
            desk.Why.Held = allowed == SaveGate.Free ? null : (desk.List.Current.Id, new(text!, allowed == SaveGate.Ask));
            if (desk.Why.Held != null)
            {
                desk.Felt(Feel.Refused);
                // Only there is room for the reason.
                if (desk.Screen != AppScreen.Details) details.Enter(0);
                // The two ways out of a restore that was cut off are there.
                if (allowed == SaveGate.CutOff && !desk.Games.Profiles.Active.Limited) options.EnterSaves();
                return;
            }
        }
        SetOverlay(false);
        desk.Store.Flush(); // A failed save never stops the game.
        desk.List.Keep();
        desk.Why.Away = null;
        desk.Renderer.Note = null;
        desk.Felt(Feel.Launch);
        // Only now: a television goes black for a moment, and a question or a refusal must not do that.
        var from = desk.List.Selection with { Shelf = desk.Under == AppScreen.Shelf, Details = desk.Screen == AppScreen.Details, Query = desk.List.Query == "" ? null : desk.List.Query };
        // An emulator that is open already is refused below. The next start asks again, so nothing hangs on this answer.
        desk.Games.Starts(start.Id);
        if (desk.Games.PcOptions(start.Id).Count > 0 && tracker.RunsAlready(start)) desk.Flow.Launch(start, from);
        else
        {
            toBegin = (start, from);
            Begin();
        }
    }

    // Once per return. After a crash of Sofaro this also opens the screen the game was started from.
    private void Return(Selection saved)
    {
        if (ReferenceEquals(saved, returned)) return;
        returned = saved;
        if (WebApps.Is(saved.Game))
        {
            // The list was never touched.
            // At once, or home would be seen as long as the button that closed the app is held.
            apps.Select(saved.Game);
            backToApps = false;
            if (desk.HasWorlds) desk.Show(AppScreen.Apps);
            return;
        }
        // The game may have been joined into another one meanwhile.
        var place = saved with { Game = desk.Games.View.Resolve(saved.Game) };
        // After a crash the list is whole again. The game was started from the results of a search.
        if (place.Query != null && desk.List.Query == "") desk.List.Search(place.Query);
        bool there = desk.List.Open(place);
        if (!there && (desk.List.Query != "" || desk.List.ConsoleFilter != null || GameLists.IsGenre(desk.List.List)))
        {
            // Found while a search or another console was open: the running game may be hidden by that.
            desk.List.Search("");
            desk.List.Filter(null, null);
            desk.Under = AppScreen.Home;
            there = desk.List.Return(place);
            desk.Displayed = null;
        }
        if (there && saved.Shelf && desk.Under != AppScreen.Shelf)
        {
            homePage.OpenShelf();
            // The saved scroll belongs to the shelf. In the whole list the game stands at another place.
            desk.List.Return(place);
        }
        var next = there && saved.Details ? AppScreen.Details : desk.Under;
        if (next != desk.Screen) desk.Show(next);
        // Also when details was open already: it can show another game now.
        if (next == AppScreen.Details) desk.Files.Ask(desk.List.Current);
    }

    private void Imported()
    {
        // While corrections are still being saved, the options already show a newer state than this one.
        if (desk.Games.Settled) options.Update();
        // Details must never change to another game by itself.
        if (!desk.List.Replace(desk.Games.View.Games, desk.Games.View.Resolve))
        {
            // The press belonged to the game that is gone, never to its neighbour.
            desk.Gate.Reset();
            desk.Starting = false;
            desk.Step(desk.List.Save);
            if (desk.Screen is AppScreen.Details or AppScreen.Options) desk.CloseMenu();
        }
        // The old id leads nowhere at the next start.
        else if (desk.List.Renamed) desk.Step(desk.List.Save);
        keys.Beside();
        desk.Row.Renew();
        desk.Displayed = null;
        details.Changed(); // Title, console and genre can be new.
        if (desk.Screen == AppScreen.Details || desk.Starting) desk.Files.Ask(desk.List.Current);
    }

    // Only home has it. Never at the start or the end of a game, and never over something that is open.
    private bool OnlyHome => desk.Screen is AppScreen.Home or AppScreen.Worlds && desk.Layer == null && !keys.IsOpen && !desk.Starting && trailers.Stage.State == TrailerState.Closed;
    private string? NamesLine() => desk.Games.Names?.Say(OnlyHome &&
        System.Environment.TickCount64 - calmSince > 10_000, desk.Games.Searching || desk.Games.LookingUp);

    // After a game, where the player sees that game and nothing is open over it.
    private string? AchievementsLine() => achievements.Line(desk.Screen is AppScreen.Home or AppScreen.Shelf or AppScreen.Details && desk.Layer == null && !keys.IsOpen && !desk.Starting && trailers.Stage.State == TrailerState.Closed);

    // How long the game was, in the same places.
    private string? AfterLine(PlayTime? played) => afterGame.Line(desk.List.Count > 0 ? desk.List.Current.Id : null,
        desk.Screen is AppScreen.Home or AppScreen.Shelf or AppScreen.Details && desk.Layer == null && !keys.IsOpen && !desk.Starting && trailers.Stage.State == TrailerState.Closed, played, System.Environment.TickCount64);

    private long calmSince; // Since when no game starts, runs or ends.

    private Dictionary<string, DateTimeOffset> LastSessions()
    {
        Dictionary<string, DateTimeOffset> last = new(StringComparer.Ordinal);
        foreach (var id in desk.Sessions.PlayedGames())
            if (desk.Sessions.Played([id])?.Last is { } at && desk.Games.View.Resolve(id) is var game && (!last.TryGetValue(game, out var other) || at > other)) last[game] = at;
        return last;
    }

    private void DrawStatus()
    {
        // Slow-start decisions require a controller even after a keyboard event.
        var hint = Keys.Shown(desk.Settings.Symbols,
            desk.Flow.State == LaunchState.StartSlow && desk.Hints.Current == Hint.Keyboard ? Hint.Neutral : desk.Hints.Current);
        if (desk.Hints.Current != Hint.Keyboard) pad = desk.Hints.Current;
        var played = desk.List.Count > 0 ? PlayTime.With(desk.Sessions.Played(DateTimeOffset.Now, desk.Games.View.Parts(desk.List.Current.Id)), desk.Games.View.Before(desk.List.Current.Id), DateTimeOffset.Now) : null;
        // On the other pages nobody would know which game is meant.
        bool named = desk.Screen is not (AppScreen.Worlds or AppScreen.Consoles or AppScreen.Apps);
        // What lasts for the whole run comes after what is only there for a moment.
        var message = desk.Flow.State switch
        {
            LaunchState.StartSlow => "Still looking for the game.",
            LaunchState.Launching => "Starting…",
            LaunchState.Running or LaunchState.Recovered =>
                switchProblem ?? (tracker.Waiting ? "Waiting for the game to come back" : hung ? Say.It("The game does not answer any more. You can close it here") : game.NoAnswer ? $"The {(desk.App == null ? "game" : "app")} does not respond" : closed.Closed ? "It runs, but it shows no window" : pause.Held ? "The game stands still" : mayPause == true && GoesOn() is { } why ? why : OperatingSystem.IsWindows() && sends?.Problem is { } silent ? silent : desk.App != null ? "Open" : "Game running"),
            LaunchState.ReturnWaiting => "Waiting for focus…",
            LaunchState.Returning => "Returning…",
            LaunchState.StartFailed or LaunchState.AlreadyRunning when desk.App == WebApps.Discord => Say.It("Discord could not be opened. It may be updating itself"),
            LaunchState.StartFailed or LaunchState.AlreadyRunning when desk.App != null => $"{desk.App.Name} could not be opened. Edge may be updating itself, or it was removed",
            LaunchState.StartFailed or LaunchState.AlreadyRunning => desk.Flow.Reason ?? "",
            _ when wake.Slow || toBegin != null => "Starting…",
            _ => desk.Warning ?? (named ? desk.AwayNow ?? desk.EndedNow : null) ?? desk.Renderer.Note ?? desk.Store.Message ?? desk.Games.Message ?? desk.Saves?.Message ?? AfterLine(played) ?? padCare.Batteries.Line(OnlyHome && !idle.Open, System.Environment.TickCount64) ?? AchievementsLine() ?? turns.Problem ?? (desk.SafeStart ? "Safe start: models and music are off" : null) ?? NamesLine() ?? desk.Games.UpdatesLine(OnlyHome && !idle.Open)
        };
        // This one is about the game on home and not for the other pages.
        desk.Said = message ?? "";
        message ??= desk.Screen == AppScreen.Shelf ? "" : desk.List.Count > 0 && (desk.Files.Known(desk.List.Current) ?? desk.Games.NeverStarts(desk.List.Current)) is { } missing ? GameDetails.Short(missing)
            : desk.List.Count > 0 && desk.List.Current.Offline ? Desk.NotConnected : "Ready to play";
        if (desk.Probe && displayProbe && File.Exists(Path.Combine(desk.Folder, "monitor.prompt")))
            message = "Turn the monitor off now, wait 10 s, turn it on";
        homePage.DrawTools();
        if (desk.Flow.State == LaunchState.Browsing && desk.List.Count == 0)
            message = desk.List.Query != "" ? "Back to clear" : desk.Warning ?? desk.Renderer.Note ?? desk.Store.Message ?? desk.Games.Message ?? (desk.Games.Searching ? "Looking for your games…" : desk.Games.Profiles.Active.Limited ? Say.It("No game is rated for this profile yet") : "No game folder and no Steam game was found");
        home.Update(desk.Flow.State, message, hint, desk.Settings.Pad, stop, played != null);
        if (game.State == SwitchState.Sofaro) desk.Quick.Message = message;
        bool asks = desk.Flow.State == LaunchState.StartSlow, begins = asks || desk.Flow.State == LaunchState.Launching;
        worldScreen.Cover(begins); // Often the picture of the start is the only one, so nothing else may stand in it.
        startScreen.Show(begins && desk.App is { } app ? new(app.Name, "Apps", message, asks, stop, desk.Settings.ReducedMotion) : begins && desk.List.Count > 0 ? new(desk.List.Current.Title ?? desk.List.Current.Id, desk.List.Current.Console,
            asks || !desk.List.Current.ViaLauncher ? message : "Starting. Its launcher opens it, that can take a moment.", asks, stop, desk.Settings.ReducedMotion) : null);
        home.Cover(begins ? StartScreen.Hints(asks, starts.MayLetGo(System.Environment.TickCount64)) : menu.Over.Hints ?? desk.Quick.View?.Hints ?? keys.Hints ?? desk.Here.Hints);
        menu.Draw();
        keys.Draw();
        padPage.Draw();
        settingsScreen.Behind = desk.Behind switch { AppScreen.Worlds => "Main menu", AppScreen.Consoles => "Consoles", AppScreen.Apps => "Apps", _ => "Home" };
        listRoom.Tick();
        settingsScreen.Show(desk.Here.Rows, pad, listRoom.Beside);
        // Over everything that hides the page it stands still, and it is gone while a game runs.
        bool looks = desk.Flow.State == LaunchState.Browsing && GetWindow().HasFocus() && boot == null && !idle.Open && !desk.SafeStart && !desk.Settings.ReducedMotion;
        if (looks && desk.Here is WelcomePage setup) introPreview.Show(setup.View, Look.Margin + Look.WelcomeWidth);
        else introPreview.Show(looks && listRoom.Beside ? desk.Here.Rows : null, Look.RowsLeft(true) + Look.RowsWidth(true));
        details.Draw(desk.Flow.State == LaunchState.Browsing && !wake.Slow && toBegin == null ? desk.Warning ?? desk.AwayNow ?? desk.EndedNow ?? AfterLine(played) ?? AchievementsLine() : message, played, stop);
        // Host measurements observe the displayed selection, independently of open.json.
        if (!desk.Probe) return;
        var title = $"{desk.Flow.State}|{desk.Flow.Input}|{desk.Displayed!.Game}|{desk.Displayed.Scroll}|{overlay}|{desk.Hints.Current.ToString().ToLowerInvariant()}";
        if (title == lastTitle) return;
        GetWindow().Title = lastTitle = title;
    }
}
