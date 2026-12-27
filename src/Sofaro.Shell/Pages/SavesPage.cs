using Sofaro.Application;
using Sofaro.Application.Saves;
using Sofaro.Core;

namespace Sofaro.Shell;

// The backups of a game. It lies over the options while it is open.
internal sealed class SavesPage(Desk desk) : IScreen
{
    private RestoreMenu? restore;

    public string Trace => $"Options,{restore!.Trace}";
    public SettingsView? Rows => restore!.View;
    public (HintKey Key, string Label)[]? Hints => restore!.View.Hints;
    public bool Covers => true;
    public bool Asks => restore?.Asks == true;

    internal void Enter()
    {
        restore = new(desk.Saves!.Of(desk.List.Current.Id), desk.List.Current.Title ?? desk.List.Current.Id, TimeProvider.System);
        desk.Layer = this;
    }

    // The backups go on, and whatever stood in the way of a start may be gone.
    public void Close()
    {
        restore = null;
        desk.Why.Held = null;
        desk.Saves?.Resume();
    }

    public void Read(Buttons held, long at) => restore!.Tick(System.Environment.TickCount64, desk.Usable && held.Accept);

    public void Interrupt() => restore!.Release();

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) restore!.Move(command.Direction);
        else if (command.Change != 0) restore!.Change(command.Change);
        else if (command.Accept) restore!.Accept();
        if (restore!.Left || command.Back && !restore.Back()) desk.Lift();
        return true;
    }
}
