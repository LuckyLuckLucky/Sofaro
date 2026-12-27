using Sofaro.Core;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// How to play on the phone. Lies over the settings. Whether the programs for it are here is looked up beside the screen.
internal sealed class PhonePage(Desk desk) : IScreen
{
    private PhoneMenu? menu;
    private Task<PhoneFacts>? looking;

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;

    internal void Enter()
    {
        menu = new(desk.Settings);
        looking = Task.Run(() => new PhoneFacts(OperatingSystem.IsWindows() && SteamFolder.Find() != null,
            File.Exists(Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "Sunshine", "sunshine.exe"))));
        desk.Layer = this;
        desk.Release();
    }

    public void Close() => (menu, looking) = (null, null);

    public void Tick()
    {
        if (looking is not { IsCompleted: true } done) return;
        looking = null;
        if (done.IsCompletedSuccessfully) menu!.Take(done.Result);
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Change != 0) menu!.Section(command.Change);
        else if (command.Back)
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
