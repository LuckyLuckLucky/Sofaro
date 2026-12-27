namespace Sofaro.Core;

public enum AppOrder { None, Refused, Moved, Start, Back }

/// <summary>The choice between the web apps. Before the very first one a page says what the buttons do, and that signing in needs a keyboard once.</summary>
public sealed class AppMenu(WebApp[] apps)
{
    private WebApp[] apps = apps;
    private int at;

    // Discord was found, or it is gone. The selection stays.
    public void Update(WebApp[] next)
    {
        if (next.SequenceEqual(apps)) return;
        var stood = Here;
        apps = next;
        at = Math.Max(0, Array.IndexOf(apps, stood));
    }

    public WebApp[] Apps => apps;
    public int Index => at;
    public WebApp Here => apps[at];

    // Back from an app: it stands there again.
    public void Select(string gameId) => at = Math.Max(0, Array.FindIndex(apps, app => WebApps.IdOf(app) == gameId));

    public AppOrder Press(Commands command)
    {
        if (command.Back) return AppOrder.Back;
        int step = command.Direction != 0 ? command.Direction : command.Console;
        if (step == 0) return command.Accept ? AppOrder.Start : command.Jump != 0 || command.Details || command.Find ? AppOrder.Refused : AppOrder.None;
        if (apps.Length < 2) return AppOrder.Refused;
        at = ((at + step) % apps.Length + apps.Length) % apps.Length;
        return AppOrder.Moved;
    }

    // The page before the first start. The names of the buttons are those of the controller in the hands of the player.
    public static SettingsLine[] Buttons(bool playStation, bool swapped)
    {
        const string help = "Signing in can be done with the keyboard on the screen. The app remembers it in a folder of its own on this PC, and Sofaro never sees a password.";
        string bottom = playStation ? "Cross" : "A", right = playStation ? "Circle" : "B", west = playStation ? "Square" : "X";
        var (accept, back) = swapped ? (right, bottom) : (bottom, right);
        return [.. new (string Name, string Does)[]
        {
            ("Left stick", "Moves the pointer"), (accept, "Clicks"), ("Right stick", "Scrolls"), (west, "Right mouse button"), (playStation ? "Triangle" : "Y", "Keyboard on the screen"), (back, "One page back"),
            ($"{back}, held", "Closes the app"), (playStation ? "Create + Options, held" : "View + Menu, held", "Back to Sofaro, the app stays open")
        }.Select(row => new SettingsLine(row.Name, row.Does, help))];
    }
}
