using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// What games need from this PC. Lies over the settings. Looked up beside the screen each time it opens, and again with A.
internal sealed class PcPage(Desk desk) : IScreen
{
    private PcMenu? menu;
    private Task<PcFacts>? looking;
    private CancellationTokenSource? stop;

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public StageItem? Subject => new(Sofaro.Integrations.Models.ModelKind.World, "pc", "", null);

    internal void Enter()
    {
        menu = new(desk.Settings);
        Look();
        desk.Layer = this;
        desk.Release();
    }

    private void Look()
    {
        if (looking != null) return;
        stop = new();
        looking = desk.Games.LookAtPc(stop.Token);
    }

    public void Close()
    {
        stop?.Cancel();
        (menu, looking, stop) = (null, null, null);
    }

    public void Tick()
    {
        if (looking is not { IsCompleted: true } done) return;
        looking = null;
        if (done.IsCompletedSuccessfully) menu!.Take(done.Result);
        else
        {
            menu!.Fail();
            GD.PushError($"This PC: {done.Exception?.InnerException}");
        }
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Accept)
        {
            Look();
            menu!.Again();
        }
        else if (command.Back)
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
