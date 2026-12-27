using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// The keys a controller sends to a game that knows only keyboard and mouse. Lies over the options of that game. The controller stands beside the rows.
// Who opens it has made sure that the game has no guard against cheating.
internal sealed class PadKeysPage(Desk desk) : IScreen
{
    private const int Leap = 10; // LB and RB in the long list of all keys.
    private PadPresetMenu? menu;
    private Action<string?> save = _ => { };
    private string? kept;

    public string Trace => $"Options,{menu!.View.Heading}/{menu.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public StageItem? Subject { get; } = new(ModelKind.World, "controller", "", null);

    /// <summary>Line is what lies with the game under PadSetup.Option, and Save gets the new one after every change, null when nothing is to be sent any more.
    /// Set are the keys the game itself has written down, where they can be read.</summary>
    internal void Enter(string title, string? line, Action<string?> save, IReadOnlyDictionary<string, string>? set = null)
    {
        var setup = PadSetup.Read(line);
        (kept, this.save) = (setup?.Line, save);
        menu = new(title, setup, desk.Settings, desk.Hints.Current == Hint.PlayStation, set);
        desk.Layer = this;
        desk.Release();
    }

    public void Close() => (menu, save) = (null, _ => { });

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Move(command.Page * Leap);
        else if (command.Change != 0) menu!.Change(command.Change);
        else if (command.Reset) menu!.Reset();
        else if (command.Accept) menu!.Accept();
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
            return true;
        }
        if (menu?.Setup?.Line is var line && line != kept) save(kept = line);
        return true;
    }
}
