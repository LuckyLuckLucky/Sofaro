using Sofaro.Core;

namespace Sofaro.Shell;

// "The same game twice?" lies over the settings.
internal sealed class TwinsPage(Desk desk) : IScreen
{
    private const int SettleMs = 600;
    private TwinsMenu? menu;
    private long moved; // Since when another pair is selected. A press that was meant for the one before does nothing.

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Selected + 1} of {menu.View.Lines.Length}/{menu.View.Lines[menu.View.Selected].Value}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public bool Wide => true; // Two names beside each other, and both have to be read whole.

    internal void Enter()
    {
        menu = new(desk.Settings, desk.Games.Twins ?? [], pair => desk.Games.Edit(library => LibraryEdits.Join(library, pair.One, pair.Other)), pair => desk.Games.Edit(library => LibraryEdits.Differ(library, pair.One, pair.Other)), desk.Games.AcrossConsoles);
        desk.Layer = this;
        desk.Release();
    }

    public void Close() => menu = null;

    // An answer is saved beside the screen, and the list follows when it is.
    public void Tick()
    {
        if (desk.Games.Twins is { } now && menu!.Update(now, desk.Games.AcrossConsoles)) moved = System.Environment.TickCount64;
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if ((command.Accept || command.Reset) && System.Environment.TickCount64 - moved < SettleMs) return true;
        else if (command.Accept) menu!.Accept();
        else if (command.Reset) menu!.Differ();
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
