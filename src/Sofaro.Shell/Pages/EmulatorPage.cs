using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Emulation;

namespace Sofaro.Shell;

// Which console has what it needs, and what Sofaro sets up in each emulator. Lies over the settings. Looked up beside the screen each time it opens,
// and again with A.
internal sealed class EmulatorPage(Desk desk) : IScreen
{
    private EmulatorMenu? menu;
    private Task<(ConsoleCheck[], EmulatorCheck[])>? looking;
    private (EmulatorWork Work, Task<SetupResult> Task)? working;
    private SetupPad pad; // For which controller they were looked at.
    private Task<EmulatorOffer>? asking;
    private EmulatorOffer? offer;
    private CancellationTokenSource? stop;
    private double part; // Written by the worker that loads.

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public StageItem? Subject => new(Sofaro.Integrations.Models.ModelKind.World, "emu", "", null);

    internal void Enter()
    {
        menu = new(desk.Settings);
        menu.Into(desk.Games.EmulatorsPlace);
        looking = desk.Games.CheckEmulators(desk.Settings.ConsolesSpeak, pad = HeldButtons.ForSetup(desk));
        desk.Layer = this;
        desk.Release();
    }

    // What is being written goes on to its end. What is being loaded stops, and nothing of it stays.
    public void Close()
    {
        stop?.Cancel();
        (menu, looking, working, asking, offer, stop) = (null, null, null, null, null, null);
    }

    public void Tick()
    {
        menu!.Pad(desk.Hints.Current == Hint.PlayStation);
        if (asking is { IsCompleted: true } known)
        {
            asking = null;
            offer = known.IsCompletedSuccessfully ? known.Result : null;
            if (known.IsFaulted && known.Exception!.InnerException is not InvalidDataException) GD.PushError($"Emulators: {known.Exception.InnerException}");
            menu.Take(offer, offer != null ? null : known.IsCanceled ? Say.It("Stopped.") : known.Exception?.InnerException is InvalidDataException told ? told.Message : Say.It("It did not work. Try it again."));
        }
        if (working is { Work: EmulatorWork.Get }) menu.Loaded(Volatile.Read(ref part));
        if (working is { Task.IsCompleted: true } ended)
        {
            working = null;
            var result = ended.Task.IsCompletedSuccessfully ? ended.Task.Result : new(ended.Task.IsCanceled ? Say.It("Stopped. Nothing of it was kept.") : Say.It("It did not work. Try it again."));
            if (ended.Task.IsFaulted) GD.PushError($"Emulators: {ended.Task.Exception!.InnerException}");
            menu.Answer(ended.Work, result.Problem, result.Kept);
            looking = desk.Games.CheckEmulators(desk.Settings.ConsolesSpeak, pad = HeldButtons.ForSetup(desk));
        }
        // Another controller was taken: what is written has to fit the one in the hand.
        if (looking == null && working == null && asking == null && HeldButtons.ForSetup(desk) != pad) looking = desk.Games.CheckEmulators(desk.Settings.ConsolesSpeak, pad = HeldButtons.ForSetup(desk));
        if (looking is not { IsCompleted: true } done) return;
        looking = null;
        if (done.IsCompletedSuccessfully) menu!.Take(done.Result.Item1, done.Result.Item2);
        else
        {
            menu!.Fail();
            GD.PushError($"Emulators: {done.Exception!.InnerException}");
        }
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Change != 0) menu!.Section(command.Change);
        else if (command.Accept)
        {
            if (looking == null && HeldButtons.ForSetup(desk) == pad && menu!.Accept() is { } wish)
                if (wish.Work == EmulatorWork.Ask) asking = desk.Games.AskForEmulator(wish.Emulator!, (stop = new()).Token);
                else if (wish.Work == EmulatorWork.Get)
                {
                    part = 0;
                    working = (wish.Work, desk.Games.GetEmulator(offer!, now => Volatile.Write(ref part, now), (stop = new()).Token));
                }
                else if (wish.Work == EmulatorWork.AskCore) asking = desk.Games.AskForCore(wish.Emulator!, (stop = new()).Token);
                else if (wish.Work == EmulatorWork.Core) working = (wish.Work, desk.Games.GetCore(offer!, (stop = new()).Token));
                else if (wish.Emulator is { } emulator) working = (wish.Work, desk.Games.SetUpEmulator(wish.Work, emulator));
                else looking = desk.Games.CheckEmulators(desk.Settings.ConsolesSpeak, pad = HeldButtons.ForSetup(desk));
        }
        else if (command.Back && menu!.Loading) stop?.Cancel();
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
