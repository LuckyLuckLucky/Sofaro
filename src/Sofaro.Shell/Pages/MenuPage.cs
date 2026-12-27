using Sofaro.Application;
using Sofaro.Application.Saves;
using Sofaro.Core;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// The menu of home. The same rows, with others on top, are the quick menu of a running game.
internal sealed class MenuPage(Desk desk, QuickScreen paint, SettingsPage settings, PowerJob power, VolumeControl? volume, VolumeControl? light, AchievementsOver over, nint window, Func<bool> endWait, Func<ProcessKey[]> itself) : IScreen
{
    internal bool Quitting;
    internal bool Closing; // The player asked the running game to close.

    public string Trace => $"Menu,{desk.Quick.View?.Trace ?? ""}";
    public (HintKey Key, string Label)[]? Hints => desk.Quick.View?.Hints;
    public bool Covers => true;

    public void Open()
    {
        var profiles = desk.Games.Profiles;
        desk.Quick.Profile = profiles.All.Length > 1 ? ProfilesMenu.Name(profiles.Active) : null;
        desk.Quick.Open(null, desk.Offered.Open && !profiles.Active.Limited);
    }
    public void Close() => desk.Quick.Close();

    // The menu has a gate of its own.
    public bool Input(Commands command, long at) => true;
    public void Read(Buttons held, long at) =>
        Press(System.Environment.TickCount64, desk.Usable && !Quitting, held);

    // Also for the menu of a running game. True: back to the game.
    internal bool Press(long now, bool enabled, Buttons held)
    {
        if (over.IsOpen)
        {
            // The rows below have no buttons meanwhile, but what they wait for goes on.
            desk.Quick.Tick(now, false, held, desk.Settings.RepeatDelayMs);
            over.Tick(now, enabled, held);
            return false;
        }
        var before = desk.Quick.View;
        var order = desk.Quick.Tick(now, enabled, held, desk.Settings.RepeatDelayMs);
        if (order != QuickOrder.None || !held.Released && !ReferenceEquals(before, desk.Quick.View))
            desk.Felt(held.Back ? Feel.Back : held.Accept || order is not (QuickOrder.None or QuickOrder.Quieter or QuickOrder.Louder) ? Feel.Accept : Feel.Move);
        return Do(order);
    }

    private Task<BackupResult?>? copy; // "Back up now" over a running game.

    // The rows that need something of this game.
    internal QuickExtras Rows => desk.App != null ? QuickExtras.App : desk.Flow.Playing == null ? QuickExtras.None : QuickExtras.Achievements | (shot != null ? QuickExtras.ScreenShot : QuickExtras.None) | (desk.Saves != null ? QuickExtras.BackUp : QuickExtras.None);

    internal AchievementsOver Over => over;

    // The way to Sofaro at once, and what an emulator has on its buttons a moment later. The page is not open yet then.
    private Task<PadShortcuts?>? pads;
    private void Keys((string, string)[] emulator) => desk.Quick.Shortcuts = MenuKeys.Of(desk.Hints.Current == Hint.PlayStation, desk.Settings.SwapConfirm, desk.App != null, [.. sent, .. emulator]);
    private (string Name, string Buttons)[] sent = []; // What the controller sends to a game that knows only the keyboard.

    internal void Shortcuts(string? game, PadSetup? sends = null)
    {
        sent = sends?.Words(desk.Hints.Current == Hint.PlayStation) ?? [];
        Keys([]);
        pads = game == null ? null : desk.Games.PadKeys(desk.Games.View.Resolve(game));
    }

    // The picture of the game from the moment before Sofaro came over it. It goes with the menu.
    private ScreenShot? shot;
    private Task<string?>? saving;

    internal void Take()
    {
        Forget();
        if (OperatingSystem.IsWindows() && desk.App == null) shot = ScreenShot.Take();
    }

    internal void Forget()
    {
        if (!OperatingSystem.IsWindows() || shot is not { } old) return;
        shot = null;
        // It can be in the middle of being written, and the screen does not wait for that.
        Task.Run(() => { if (OperatingSystem.IsWindows()) old.Dispose(); });
    }

    private void SavePicture()
    {
        if (!OperatingSystem.IsWindows() || shot is not { } one || saving != null || desk.Quick.View is not { } view) return;
        // A test run would fill the pictures of the player.
        var pictures = desk.Probe ? desk.Folder : System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyPictures);
        var folder = Path.Combine(pictures == "" ? desk.Folder : pictures, "Sofaro", PictureFolder.Of(view.Title));
        desk.Quick.Copied = Say.It("Saving the picture…");
        saving = Task.Run(() => OperatingSystem.IsWindows() ? one.Save(folder, DateTime.Now) : null);
    }

    // Every frame, also when another page is open. Inside: Sofaro is in front while a game runs.
    internal void Work(bool inside)
    {
        if (power.Finished(out var refused)) desk.Quick.PowerAnswer(refused);
        volume?.Tick(System.Environment.TickCount64, inside);
        desk.Quick.Volume = volume?.Shown;
        light?.Tick(System.Environment.TickCount64, inside);
        desk.Quick.Brightness = light?.Shown?.Percent;
        desk.Quick.Achieved = over.Says;
        if (pads is { IsCompleted: true } found)
        {
            pads = null;
            bool playStation = desk.Hints.Current == Hint.PlayStation;
            if (found.IsCompletedSuccessfully && found.Result is { } known) Keys([.. known.All.Where(one => one.Buttons.Length > 0).Select(one => (one.Action, PadShortcuts.Name(one.Buttons, playStation)))]);
        }
        if (saving is { IsCompleted: true } saved)
        {
            saving = null;
            desk.Quick.Copied = saved.IsCompletedSuccessfully && saved.Result is { } path ? Say.It($"Saved in your pictures: Sofaro, {Path.GetFileName(Path.GetDirectoryName(path)!)}") : Say.It("The picture could not be saved.");
        }
        if (copy == null) return;
        // The menu can have been closed and opened again meanwhile.
        desk.Quick.Copied = SaveTexts.Copying;
        if (copy is not { IsCompleted: true } done) return;
        copy = null;
        desk.Quick.Copied = SaveTexts.Copied(done.Result);
    }

    internal void Draw() => paint.Show(desk.Quick.View, () => desk.Row.Picture);

    // What the menu decided. True: back to the game.
    private bool Do(QuickOrder order)
    {
        if (order != QuickOrder.None) desk.Traces.Switch("order", order.ToString());
        if (order is QuickOrder.Resume or QuickOrder.BackUp or QuickOrder.AskToClose or QuickOrder.Force or QuickOrder.Sleep or QuickOrder.Restart or QuickOrder.ShutDown) desk.GameNeeded();
        // The game is over and only its launcher is left. Then the end is what the player means.
        if ((order is QuickOrder.AskToClose or QuickOrder.Force) && endWait())
        {
            Closing = true;
            return false;
        }
        switch (order)
        {
            case QuickOrder.Resume: return true;
            case QuickOrder.Close: desk.CloseMenu(); break;
            case QuickOrder.Settings: desk.Show(AppScreen.Settings); break;
            case QuickOrder.Import:
                desk.Show(AppScreen.Settings);
                settings.ToImport();
                break;
            case QuickOrder.NotNow:
                desk.Store.Change(desk.Settings with { OfferImport = false });
                desk.CloseMenu();
                break;
            case QuickOrder.Places: desk.Show(AppScreen.Places); break;
            case QuickOrder.Profile:
                desk.Show(AppScreen.Settings);
                settings.ToProfiles();
                break;
            case QuickOrder.PlayTime: desk.Show(AppScreen.PlayTime); break;
            case QuickOrder.Random: desk.CloseMenu(games: true); desk.Home.Random(); break;
            case QuickOrder.Quit: Quitting = true; break;
            case QuickOrder.Achievements:
                if (!over.Enter()) desk.Felt(Feel.Refused);
                break;
            case QuickOrder.BackUp when copy == null && desk.Flow is { Playing: { } playing, Since: { } since }:
                copy = desk.Saves?.Now(desk.Games.View.Resolve(playing.Game), since);
                desk.Quick.Copied = SaveTexts.Copying;
                break;
            case QuickOrder.Quieter: volume?.Change(-5); break;
            case QuickOrder.Louder: volume?.Change(5); break;
            case QuickOrder.Mute: volume?.Mute(); break;
            case QuickOrder.Darker: light?.Change(-10); break;
            case QuickOrder.Brighter: light?.Change(10); break;
            case QuickOrder.ScreenShot: SavePicture(); break;
            case QuickOrder.AskToClose:
                Closing = true;
                int windows = desk.Flow.LiveGame is { } asked ? GameClose.Ask(asked, desk.Flow.Live, window, itself()) : 0;
                desk.Traces.Switch("asked to close", windows.ToString());
                if (windows == 0) desk.Quick.NotAsked();
                break;
            case QuickOrder.Force:
                if (desk.Flow.LiveGame is { } ending) desk.Traces.Switch("not ended", GameClose.Force(ending, desk.Flow.Live, itself()).ToString());
                break;
            case QuickOrder.Sleep or QuickOrder.Restart or QuickOrder.ShutDown:
                desk.Store.Flush(); // Windows may end Sofaro before the next frame.
                desk.Flow.StillRunning();
                if (!power.Start(order switch
                    {
                        QuickOrder.Sleep => PowerAction.Sleep,
                        QuickOrder.Restart => PowerAction.Restart,
                        _ => PowerAction.ShutDown
                    })) desk.Quick.PowerAnswer("Windows has not answered the last request yet.");
                break;
        }
        return false;
    }
}
