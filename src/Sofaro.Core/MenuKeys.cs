namespace Sofaro.Core;

/// <summary>What the page "Shortcuts" of the menu over a game says: how to get to Sofaro, and what really lies on the buttons of an emulator.</summary>
public static class MenuKeys
{
    public static (string Name, string Buttons)[] Of(bool playStation, bool safe, bool app, (string Name, string Buttons)[] emulator)
    {
        var both = playStation ? Say.It("Create + Options, held") : Say.It("View + Menu, held");
        return [(Say.It("This menu, and back"), both), .. app ? AppMenu.Buttons(playStation, safe).Where(line => line.Name != both).Select(line => (line.Value, line.Name)) : [], .. emulator];
    }
}
