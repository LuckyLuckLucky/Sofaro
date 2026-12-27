using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// Folders with games that the player names. Lies over the settings, or over the first pages.
internal sealed class FoldersPage(Desk desk) : IScreen
{
    private FolderMenu? menu;
    private Task<FolderLook>? looking;
    private Action? after;
    internal Action Changed = () => { }; // The settings are other ones now.

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public StageItem? Subject => new(ModelKind.World, "pc", "", null);
    public bool Asks => after != null; // As the first pages do.

    // After: what comes back when it closes. Without it the settings.
    internal void Enter(Action? after = null)
    {
        this.after = after;
        menu = new(desk.Settings, after == null ? Say.It("Settings") : Say.It("Where are your games?"));
        desk.Layer = this;
        desk.Release();
    }

    public void Close() => (menu, looking, after) = (null, null, null);

    public void Tick()
    {
        if (looking is { IsCompleted: true } done)
        {
            looking = null;
            if (done.IsCompletedSuccessfully) menu!.Take(done.Result);
            else GD.PushError($"Folders: {done.Exception?.InnerException}");
        }
        // The answer for a folder that the player has left is not taken, then the next one is read.
        if (looking == null && menu!.Wants(out var folder)) looking = desk.Games.Look(folder);
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Accept)
        {
            menu!.Accept();
            if (menu.Settings != desk.Settings)
            {
                desk.Store.Change(menu.Settings);
                Changed();
            }
        }
        else if (command.Back && !menu!.Back())
        {
            var back = after;
            desk.Lift();
            back?.Invoke();
            desk.Release();
        }
        return true;
    }
}
