namespace Sofaro.Core;

public enum QuickItem
{
    // The list of a running game and the list of home.
    Import, NotNow, Resume, Achievements, BackUp, ScreenShot, Shortcuts, QuitGame, Volume, Brightness, Settings, Profile, Places, Random, PlayTime, Quit, Sleep, Restart, ShutDown,
    // The answers on the other pages.
    Cancel, Confirm, KeepWaiting, BackToGame, Force,
    // One line of the page with the shortcuts. It only says something.
    Key
}

public enum QuickPage { List, Ask, Closing, NotClosed, Forcing, Power, Shortcuts }

// What the shell has to do. The menu itself never touches the game, the PC or the volume. Quit is Sofaro itself.
public enum QuickOrder
{
    None, Resume, Close, AskToClose, Force, Quieter, Louder, Mute, Settings, Quit, Sleep, Restart, ShutDown, Achievements, BackUp, Import, NotNow, Places, Random, PlayTime, ScreenShot, Darker, Brighter, Profile
}

// Rows that wait for their function. Without it they are not shown.
[Flags]
// App: what runs is no game but a page like Netflix, and the texts say so.
public enum QuickExtras { None = 0, Achievements = 1, BackUp = 2, App = 4, ScreenShot = 8 }

// Less and More say whether left and right change something.
public sealed record QuickRow(QuickItem Item, string Name, string Note = "", string Value = "", bool Less = false, bool More = false);

// Everything the screen shows. A new object means something changed.
public sealed record QuickView(QuickPage Page, QuickItem Subject, string Title, string Text, QuickRow[] Rows, int Selected,
    (HintKey Key, string Label)[] Hints)
{
    // For screen.csv: where the selection is and what it shows, without the seconds that count down.
    public string Trace
    {
        get
        {
            var row = Rows[Selected];
            var item = row.Value == "" ? $"{row.Item}" : $"{row.Item}/{row.Value}";
            return Page switch
            {
                QuickPage.List => item,
                QuickPage.Shortcuts => $"{Page}/{row.Name}",
                QuickPage.Ask or QuickPage.Power => $"{Page} {Subject}/{item}",
                _ => $"{Page}/{item}"
            };
        }
    }
}

/// <summary>The menu over a running game and on home. One Tick per frame; times are milliseconds of one steady clock.</summary>
public sealed class QuickMenu(QuickExtras always = QuickExtras.None)
{
    private readonly QuickExtras always = always;
    private QuickExtras extras = always; // Fixed while the menu is open, so no row moves under the selection.
    private string? copied, achieved;
    // SAFE-16: this long the game may take to close by itself.
    public const int CloseMs = 15_000;
    public const int ForceMs = 5_000, WindowsMs = 20_000;
    private const int RepeatMs = 100;

    private readonly PressGate gate = new();
    private string? game;
    private bool offer; // The import from Lumen. Fixed while the menu is open, so no row moves under the selection.
    private string message = "", reason = "";
    private string? pads, battery; // Battery is what the menu shows. Whether it has that line is decided when it opens, so no row moves under the selection.
    private Volume? volume;
    // Reading the volume takes a moment. Only after that it counts as unknown.
    private const int ReadingMs = 2_500;
    private long? unread;
    private bool unreadable;
    private int? light;
    private (string Name, string Buttons)[] keys = [];
    private QuickPage page;
    private QuickItem subject;
    private int selected;
    private bool asked; // The game got the request and can still answer it.
    private long now, deadline, shownSeconds;
    private QuickOrder waiting; // Leaves once every button is released.
    private Commands repeating;
    private long repeatAt;

    // Null while the menu is closed.
    public QuickView? View { get; private set; }

    // What the switch between game and Sofaro has to say. Shown above the list.
    public string Message
    {
        set
        {
            if (message == value) return;
            message = value;
            if (page == QuickPage.List) Build();
        }
    }

    // The batteries of the controllers, as PadBatteries says it. Null when nobody knows them.
    public string? Pads
    {
        set
        {
            if (pads == value) return;
            pads = value;
            if (View == null || battery == null) return;
            battery = value;
            if (page == QuickPage.List) Build();
        }
    }

    // Null is unknown: it is shown as that and cannot be changed.
    public Volume? Volume
    {
        set
        {
            if (volume == value) return;
            volume = value;
            if (page == QuickPage.List) Build();
        }
    }

    // The brightness of the screen in percent. Null: it does not answer, and then there is no row. The answer can come after the menu has opened,
    // so the selection stays on its row.
    public int? Brightness
    {
        set
        {
            if (light == value) return;
            var stood = View is { Page: QuickPage.List } view && page == QuickPage.List ? view.Rows[view.Selected].Item : (QuickItem?)null;
            light = value;
            if (stood is not { } item) return;
            selected = Math.Clamp(Array.FindIndex(Rows(), row => row.Item == item) is >= 0 and var at ? at : selected, 0, Rows().Length - 1);
            Build();
        }
    }

    // What the page "Shortcuts" lists. Without any the row is not there. More can be found while the menu is open.
    public (string Name, string Buttons)[] Shortcuts
    {
        set
        {
            keys = value;
            if (page != QuickPage.Shortcuts) return;
            selected = Math.Clamp(selected, 0, Math.Max(0, keys.Length - 1));
            if (keys.Length > 0) Build();
            else Go(QuickPage.List);
        }
    }

    // What is known about the achievements of this game. Null until somebody has looked.
    public string? Achieved
    {
        set
        {
            if (achieved == value) return;
            achieved = value;
            if (page == QuickPage.List) Build();
        }
    }

    // What became of "Back up now" or of the screenshot. Null while nobody has asked for it.
    public string? Copied
    {
        set
        {
            if (copied == value) return;
            copied = value;
            if (page == QuickPage.List) Build();
        }
    }

    // Who plays now. Null: there is only one, and no row for it. Set before the menu opens.
    public string? Profile { private get; set; }

    // Null opens it on home, without a game.
    public void Open(string? runningGame, bool offerImport = false, QuickExtras rows = QuickExtras.None)
    {
        (extras, copied, achieved) = (always | rows, null, null);
        game = runningGame;
        offer = offerImport && runningGame == null;
        message = "";
        battery = pads;
        unread = null;
        unreadable = false;
        View = new(QuickPage.List, default, "", "", [], 0, []);
        Go(QuickPage.List);
    }

    // Opened with one row already selected, for example by the shortcut for sleep.
    // From: only while that row is still selected. The player has not gone on yet.
    public void Choose(QuickItem item, QuickItem? from = null)
    {
        if (View is { } view && page == QuickPage.List && (from == null || view.Rows[view.Selected].Item == from)) Go(QuickPage.List, item);
    }

    // The game ended or is in front again. Nothing of an open question or a wait is left.
    public void Close()
    {
        View = null;
        page = QuickPage.List;
        waiting = QuickOrder.None;
        gate.Reset();
        repeating = default;
    }

    // A controller vanished or came back: what is held now means nothing, and an order that still waits is gone.
    public void Interrupt()
    {
        if (waiting != QuickOrder.None) Go(QuickPage.List, subject);
        gate.Reset();
        repeating = default;
    }

    // No window of the game could be asked to close.
    public void NotAsked()
    {
        if (View == null || page != QuickPage.Closing) return;
        asked = false;
        reason = $"{game} could not be asked to close. It may be showing a question of its own.";
        Go(QuickPage.NotClosed);
    }

    // Null: Windows accepted the request. After sleep this comes when the PC is awake again.
    public void PowerAnswer(string? problem)
    {
        if (View == null || page != QuickPage.Power) return;
        if (problem == null && subject == QuickItem.Sleep) Go(QuickPage.List);
        else if (problem != null)
        {
            reason = problem;
            deadline = 0;
            Build();
        }
    }

    // Active: Sofaro has the focus and the menu is what the player sees. Waiting goes on without it.
    public QuickOrder Tick(long time, bool active, Buttons buttons, int repeatDelayMs)
    {
        now = time;
        if (View == null) return QuickOrder.None;
        Wait();
        unread = volume == null ? unread ?? now : null;
        if (unreadable != now - unread >= ReadingMs)
        {
            unreadable = !unreadable;
            if (page == QuickPage.List) Build();
        }
        bool pressed = gate.Press(active, buttons.Released);
        if (waiting != QuickOrder.None)
        {
            if (!active) Go(QuickPage.List, subject);
            else if (buttons.Released) return Take();
            return QuickOrder.None;
        }
        // The same directions as in the settings: up and down select, left and right change.
        var command = buttons.On(AppScreen.Settings) with { Page = 0, Reset = false };
        if (!active || !command.Repeats || command != repeating) repeating = default;
        if (!pressed)
        {
            if (repeating == default || now < repeatAt) return QuickOrder.None;
            repeatAt = now + RepeatMs;
            return Step(command);
        }
        // A direction wins, so a slipping thumb moves the selection instead of confirming it.
        if (command.Direction == 0 && command.Change == 0) return command.Accept || command.Back ? Press(command) : QuickOrder.None;
        if (command.Repeats) repeating = command;
        repeatAt = now + repeatDelayMs;
        return Step(command);
    }

    private QuickOrder Take()
    {
        var order = waiting;
        waiting = QuickOrder.None;
        deadline = order == QuickOrder.Sleep ? 0 : now + WindowsMs;
        return order;
    }

    private void Wait()
    {
        if (deadline == 0) return;
        if (now < deadline)
        {
            if (page == QuickPage.Closing && Seconds != shownSeconds) Build();
            return;
        }
        deadline = 0;
        switch (page)
        {
            case QuickPage.Closing:
                reason = $"{game} did not close within {CloseMs / 1000} s. It may be waiting for an answer.";
                Go(QuickPage.NotClosed);
                break;
            case QuickPage.Forcing:
                reason = $"{game} is still running. Windows could not end it.";
                Go(QuickPage.NotClosed);
                break;
            case QuickPage.Power:
                reason = "Windows is still running. Another program may be waiting for an answer.";
                Build();
                break;
        }
    }

    private long Seconds => (deadline - now + 999) / 1000;

    // Select or change. The only things a held direction repeats.
    private QuickOrder Step(Commands command)
    {
        if (command.Direction != 0)
        {
            int next = Math.Clamp(selected + command.Direction, 0, View!.Rows.Length - 1);
            if (next == selected) return QuickOrder.None;
            selected = next;
            Build();
            return QuickOrder.None;
        }
        var row = View!.Rows[selected];
        if (row.Item == QuickItem.Brightness) return command.Change < 0 && row.Less ? QuickOrder.Darker : command.Change > 0 && row.More ? QuickOrder.Brighter : QuickOrder.None;
        return command.Change < 0 && row.Less ? QuickOrder.Quieter : command.Change > 0 && row.More ? QuickOrder.Louder : QuickOrder.None;
    }

    private QuickOrder Press(Commands command)
    {
        if (command.Back)
        {
            if (page == QuickPage.List) return game == null ? QuickOrder.Close : QuickOrder.Resume;
            Go(QuickPage.List, page == QuickPage.Shortcuts ? QuickItem.Shortcuts : page is QuickPage.Ask or QuickPage.Power ? subject : QuickItem.QuitGame);
            return QuickOrder.None;
        }
        var item = View!.Rows[selected].Item;
        switch (item)
        {
            case QuickItem.QuitGame or QuickItem.Restart or QuickItem.ShutDown:
                subject = item;
                Go(QuickPage.Ask);
                return QuickOrder.None;
            case QuickItem.Shortcuts:
                Go(QuickPage.Shortcuts);
                return QuickOrder.None;
            case QuickItem.Sleep:
                subject = item;
                return Power(QuickOrder.Sleep);
            case QuickItem.Confirm when subject == QuickItem.QuitGame:
                asked = true;
                deadline = now + CloseMs;
                Go(QuickPage.Closing);
                return QuickOrder.AskToClose;
            case QuickItem.Confirm:
                return Power(subject == QuickItem.Restart ? QuickOrder.Restart : QuickOrder.ShutDown);
            case QuickItem.KeepWaiting:
                // Without asking again: a second request can answer the game's own question.
                deadline = now + CloseMs;
                Go(QuickPage.Closing);
                return QuickOrder.None;
            case QuickItem.Force:
                asked = false;
                deadline = now + ForceMs;
                Go(QuickPage.Forcing);
                return QuickOrder.Force;
            case QuickItem.Cancel:
                Go(QuickPage.List, subject);
                return QuickOrder.None;
            case QuickItem.BackToGame:
                Go(QuickPage.List);
                return QuickOrder.Resume;
            default:
                return item switch
                {
                    QuickItem.Resume => QuickOrder.Resume,
                    QuickItem.Achievements => QuickOrder.Achievements,
                    QuickItem.BackUp => QuickOrder.BackUp,
                    QuickItem.ScreenShot => QuickOrder.ScreenShot,
                    QuickItem.Settings => QuickOrder.Settings,
                    QuickItem.Places => QuickOrder.Places,
                    QuickItem.Profile => QuickOrder.Profile,
                    QuickItem.Random => QuickOrder.Random,
                    QuickItem.PlayTime => QuickOrder.PlayTime,
                    QuickItem.Quit => QuickOrder.Quit,
                    QuickItem.Import => QuickOrder.Import,
                    QuickItem.NotNow => QuickOrder.NotNow,
                    QuickItem.Volume when volume != null => QuickOrder.Mute,
                    _ => QuickOrder.None
                };
        }
    }

    // The page answers at once, but the order waits: letting go of the button must not wake the PC again.
    private QuickOrder Power(QuickOrder order)
    {
        reason = "";
        Go(QuickPage.Power);
        waiting = order;
        return QuickOrder.None;
    }

    // Every new page starts with everything released, so one press never answers two pages.
    private void Go(QuickPage next, QuickItem? select = null)
    {
        page = next;
        if (next is not (QuickPage.Closing or QuickPage.Forcing)) deadline = 0;
        waiting = QuickOrder.None;
        gate.Reset();
        repeating = default;
        selected = 0;
        if (select is { } wanted) selected = Math.Max(0, Array.FindIndex(Rows(), r => r.Item == wanted));
        Build();
    }

    private void Build()
    {
        if (View == null) return;
        shownSeconds = Seconds;
        var rows = Rows();
        View = new(page, subject, Title(), Text(), rows, selected, Hints(rows[selected]));
    }

    private string What => extras.HasFlag(QuickExtras.App) ? "app" : "game";

    private QuickRow[] Rows() => page switch
    {
        QuickPage.List when game == null => [.. OfferRows(), new(QuickItem.Settings, "Settings", "Display, controller, about"),
            .. Profile is { } plays ? [new QuickRow(QuickItem.Profile, Say.It("Profile"), Say.It("Who plays now"), plays)] : Array.Empty<QuickRow>(),
            new(QuickItem.Places, "Consoles and lists", "Go straight to one of them"),
            new(QuickItem.Random, "Random game", "Selects one, does not start it"),
            new(QuickItem.PlayTime, "Play time", "What you played, how long and when"),
            new(QuickItem.Quit, "Quit Sofaro", "Back to Windows"), .. PowerRows()],
        QuickPage.List => [.. GameRows(), .. PowerRows()],
        // The harmless answer comes first everywhere.
        QuickPage.Ask => [new(QuickItem.Cancel, "Cancel"), new(QuickItem.Confirm, Name(subject))],
        QuickPage.Closing => [new(QuickItem.BackToGame, $"Back to the {What}", "It may ask whether to save")],
        QuickPage.NotClosed when asked => [new(QuickItem.KeepWaiting, "Keep waiting", $"Another {CloseMs / 1000} s"), .. ForceRows()],
        QuickPage.NotClosed => ForceRows(),
        QuickPage.Forcing => [new(QuickItem.BackToGame, $"Back to the {What}")],
        QuickPage.Shortcuts => [.. keys.Select(key => new QuickRow(QuickItem.Key, key.Name, Value: key.Buttons))],
        _ => [new(QuickItem.Cancel, "Back to the menu")]
    };

    private QuickRow[] OfferRows() => !offer ? [] : [new(QuickItem.Import, "Import from Lumen", "You see first what would happen"),
        new(QuickItem.NotNow, "Not now", "Stays in the settings, under Library")];

    private QuickRow[] ForceRows() => [new(QuickItem.BackToGame, $"Back to the {What}", "It may be waiting for an answer"),
        new(QuickItem.Force, "Force it to close", "Unsaved progress is lost")];

    private IEnumerable<QuickRow> GameRows()
    {
        yield return new(QuickItem.Resume, "Resume", $"Back to the {What}");
        if (extras.HasFlag(QuickExtras.Achievements)) yield return new(QuickItem.Achievements, "Achievements", "Of this game", achieved ?? "");
        if (extras.HasFlag(QuickExtras.BackUp)) yield return new(QuickItem.BackUp, "Back up now", "A copy of the save while the game runs");
        if (extras.HasFlag(QuickExtras.ScreenShot)) yield return new(QuickItem.ScreenShot, Say.It("Screenshot"), Say.It("Of the moment before this menu"));
        if (keys.Length > 0) yield return new(QuickItem.Shortcuts, Say.It("Shortcuts"), Say.It("What the buttons do while you play"));
        yield return new(QuickItem.QuitGame, Name(QuickItem.QuitGame), "Asks first");
        yield return volume is { } known
            ? new(QuickItem.Volume, "Volume", "Of the whole PC", known.Muted ? "Muted" : $"{known.Percent} %",
                known.Percent > 0, known.Muted || known.Percent < 100)
            : new(QuickItem.Volume, "Volume", unreadable ? "Cannot be read" : "Of the whole PC", unreadable ? "Unknown" : "");
        if (light is { } bright) yield return new(QuickItem.Brightness, Say.It("Brightness"), Say.It("Of the screen itself"), $"{bright} %", bright > 0, bright < 100);
    }

    private QuickRow[] PowerRows() => [new(QuickItem.Sleep, Name(QuickItem.Sleep), game == null ? "Everything stays open. View + Menu held on home leads here" : $"The {What} stays open"),
        new(QuickItem.Restart, Name(QuickItem.Restart), "Asks first"), new(QuickItem.ShutDown, Name(QuickItem.ShutDown), "Asks first")];

    private string Name(QuickItem item) => item switch
    {
        QuickItem.QuitGame => What == "app" ? "Close app" : "Quit game",
        QuickItem.Restart => "Restart",
        QuickItem.ShutDown => "Shut down",
        _ => "Sleep"
    };

    private string Title() => (page, subject) switch
    {
        (QuickPage.List, _) => game ?? "Menu",
        (QuickPage.Shortcuts, _) => Say.It("Shortcuts"),
        (QuickPage.Ask, QuickItem.QuitGame) => What == "app" ? "Close the app?" : "Quit the game?",
        (QuickPage.Ask, QuickItem.Restart) => "Restart the PC?",
        (QuickPage.Ask, _) => "Shut down the PC?",
        (QuickPage.Power, _) => Name(subject),
        (QuickPage.NotClosed, _) => "Still open",
        _ => Name(QuickItem.QuitGame)
    };

    private string Text() => (page, subject) switch
    {
        // The answer to a press comes first. It stands above the rows, because their notes are not there when many rows or large text need the room.
        (QuickPage.List, _) when copied != null => copied,
        (QuickPage.Shortcuts, _) => game ?? "",
        (QuickPage.List, _) => battery == null ? message : message == "" ? battery : $"{message} · {battery}",
        (QuickPage.Ask, QuickItem.QuitGame) when What == "app" => $"{game} closes, whatever it is playing.",
        (QuickPage.Ask, QuickItem.QuitGame) => $"What you have not saved in {game} may be lost.",
        (QuickPage.Ask, _) => game == null ? "Everything that is open closes. What is not saved there may be lost."
            : $"{game} is still open. What you have not saved may be lost.",
        (QuickPage.Closing, _) => $"{game} was asked to close. Sofaro waits {Seconds} s for it.",
        (QuickPage.NotClosed, _) => reason + " If you force it, everything since your last save is lost.",
        (QuickPage.Forcing, _) => $"{game} is being closed…",
        (_, _) when reason != "" => reason,
        (_, QuickItem.Sleep) => "The PC goes to sleep…",
        (_, QuickItem.Restart) => "Windows restarts…",
        _ => "Windows shuts down…"
    };

    private (HintKey, string)[] Hints(QuickRow row)
    {
        string back = page != QuickPage.List ? "Back" : game == null ? "Close" : $"Back to {What}";
        if (row.Item == QuickItem.Key) return [(HintKey.Back, back)];
        if (row.Item == QuickItem.Brightness) return [(HintKey.Change, "Change"), (HintKey.Back, back)];
        if (row.Item != QuickItem.Volume) return [(HintKey.Accept, "Select"), (HintKey.Back, back)];
        return volume is not { } known ? [(HintKey.Back, back)]
            : [(HintKey.Change, "Change"), (HintKey.Accept, known.Muted ? "Sound on" : "Mute"), (HintKey.Back, back)];
    }
}
