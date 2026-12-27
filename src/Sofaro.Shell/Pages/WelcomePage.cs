using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// The first pages for a new player. They lie over the settings, from which they can be opened again.
internal sealed class WelcomePage(Desk desk, WelcomeScreen paint) : IScreen
{
    private FirstPages? pages;
    private bool again;
    internal bool Again => again;
    internal SettingsView? View => pages?.View;

    internal Action Changed = () => { }; // The settings are other ones now.
    internal Action<bool, PlayersHere> After = (_, _) => { }; // What opens next: the import from Lumen, the profiles.
    private Task<(ConsoleCheck[] Consoles, EmulatorCheck[])>? checking;
    private (int Ready, int All)? consoles;
    private Task? opening;
    private SetupPad pad; // For which controller the emulators were looked at.
    private Task<string>? setting; // Setting up the emulators, one after the other. What could not be done, empty when all was.
    private string? went;

    public string Trace => $"Welcome,{pages!.View.Trace}";
    public (HintKey Key, string Label)[]? Hints => pages!.View.Hints;
    public bool Covers => true;
    public bool HasObject => true; // The search finds games while these pages are open.
    public bool Asks => true;

    // At the start, over home. Nothing else has been drawn yet.
    internal void Begin()
    {
        desk.Show(AppScreen.Settings);
        Enter(again: false);
    }

    internal void Enter() => Enter(again: true);

    private void Enter(bool again)
    {
        this.again = again;
        (checking, consoles, went) = (null, null, null);
        pages = new(desk.Settings, again)
        {
            Search = () =>
            {
                (checking, consoles) = (null, null);
                desk.Games.Search();
            },
            OpenModels = OpenModels,
            SetUpEmulators = SetUp,
            WatchIntro = () => desk.WatchIntro(),
            OpenFolders = desk.Games.Searches ? ToFolders : null
        };
        desk.Layer = this;
        desk.Release();
    }

    public void Close()
    {
        pages = null;
        paint.Show(null);
        desk.Row.CloseStage();
        desk.Displayed = null; // Home has drawn nothing meanwhile.
    }

    // One quiet object for each step, never two: what the step is about.
    private static StageItem Object(int step) => step switch
    {
        0 => new(ModelKind.World, "controller", "", null), 1 => new(ModelKind.World, "emu", "", null), 2 => new(ModelKind.World, "pc", "", null), 3 => Console("Super Nintendo Entertainment System"),
        4 => new(ModelKind.World, "apps", "", null), 5 => Console("Nintendo Game Boy Advance"), 6 => Console("Sony PlayStation"), 7 => IntroPreview.Room, 8 => Console("Nintendo Switch"), _ => Console("Arcade")
    };
    private static StageItem Console(string name) => new(ModelKind.Console, Consoles.File(name), name, null);
    private int step;

    internal FoldersPage? Folders { get; set; }

    // This page stays as it is below the other one, and goes on where it was.
    private void ToFolders()
    {
        paint.Show(null);
        Folders!.Enter(() =>
        {
            pages!.Use(desk.Settings);
            (checking, consoles) = (null, null);
            desk.Layer = this;
        });
    }

    private string[] Waiting => checking is { IsCompletedSuccessfully: true } known
        ? [.. known.Result.Item2.Where(one => one is { Program: not null, Sheet: { Known: true, Refuses: false, Problem: null, CanUndo: false, Changes.Length: > 0 } }).Select(one => one.Name)] : [];

    // Exactly what was looked at a moment ago, see SetUpEmulator. Each one is copied first.
    private void SetUp()
    {
        var names = Waiting;
        if (names.Length == 0 || HeldButtons.ForSetup(desk) != pad) return; // It is looked at again in this moment.
        setting ??= Task.Run(async () =>
        {
            List<string> bad = [];
            foreach (var name in names)
                if ((await desk.Games.SetUpEmulator(EmulatorWork.SetUp, name).ConfigureAwait(false)).Problem is { } problem) bad.Add($"{name}: {problem}");
            return string.Join(" ", bad);
        });
    }

    private void OpenModels()
    {
        var folder = Path.Combine(desk.Folder, "models", "consoles");
        opening ??= Task.Run(() =>
        {
            Directory.CreateDirectory(folder);
            using var opened = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        });
    }

    private void Draw(FirstPages now)
    {
        int before = step;
        step = now.View.Group;
        paint.Show(now.View);
        desk.Row.ShowStage(Object(step), step < before ? -1 : 1, desk.Settings.ReducedMotion);
        desk.Row.Stage.Tick(desk.Seen);
    }

    public bool Input(Commands command, long at)
    {
        var now = pages!;
        if (command.Direction != 0) now.Move(command.Direction);
        else if (command.Change != 0) now.Change(command.Change);
        else if (command.Accept) now.Accept();
        else if (command.Back) now.Back();
        else if (command.Reset) now.Skip();
        if (now.Settings != desk.Settings)
        {
            desk.Store.Change(now.Settings);
            Look.Use(desk.Settings);
            Changed();
        }
        if (now.Over) Leave(now.Imports, now.Players);
        return true;
    }

    private void Leave(bool import, PlayersHere players)
    {
        desk.Store.Flush(); // They never come again by themselves.
        desk.Lift();
        desk.Release();
        if (import || players != PlayersHere.One) After(import, players);
        else if (!again) desk.CloseMenu();
    }

    public void Tick()
    {
        if (pages is not { } now) return;
        if (opening is { IsCompleted: true } shown)
        {
            if (shown.IsFaulted) Godot.GD.PushError($"Folder for models: {shown.Exception!.InnerException}");
            opening = null;
        }
        // Once the search is through: it knows the games then.
        // The first button of another controller can come after they were looked at. What is written has to fit the one in the hand.
        if (setting == null && HeldButtons.ForSetup(desk) is var held && held != pad) (pad, checking) = (held, null);
        if (checking == null && !desk.Games.Info.Searching) checking = desk.Games.CheckEmulators(desk.Settings.ConsolesSpeak, pad);
        if (consoles == null && checking is { IsCompletedSuccessfully: true } known) consoles = (known.Result.Consoles.Count(one => one.State is ConsoleState.Ready or ConsoleState.Some), known.Result.Consoles.Length);
        if (setting is { IsCompleted: true } done)
        {
            went = done.IsCompletedSuccessfully ? done.Result : done.Exception!.InnerException!.Message;
            (setting, checking) = (null, null); // Looked at again: what is set up waits no more.
        }
        // While it is looked at again nothing jumps.
        if (setting != null || checking is { IsCompletedSuccessfully: true }) now.Emulators(setting != null ? [] : Waiting, setting != null, went);
        now.Update(desk.Games.Info, desk.Games.View.Games.Games.Length, desk.Games.HasPlaynite(desk.Playnite) == true, consoles);
        Draw(now);
    }
}
