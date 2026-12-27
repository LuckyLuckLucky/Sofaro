using System.Diagnostics;
using System.Globalization;
using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// The room behind settings, lists, options and achievements. First version, its look is not approved yet (114): what the rows are about stands
// beside them. Without room for that the rows go over the whole picture, and only the light of the game is behind them.
internal sealed class ListRoom(Desk desk)
{
    private const int RestMs = 220;
    private readonly Rest<StageItem> rest = new(RestMs);
    private bool open;
    private int row;

    private bool Inside => desk.Flow.State == LaunchState.Browsing && desk.Here.InRoom;

    // Something stands beside the rows.
    internal bool Beside { get; private set; }

    // Asked before home draws its row, because the cases need their places back.
    internal void Leave()
    {
        if (!open || Inside) return;
        (open, Beside) = (false, false);
        rest.Clear();
        Write();
        if (desk.Here is WorldsPage or AppsPage or WelcomePage) return; // They have put up their own by now.
        desk.Row.CloseStage();
        desk.Displayed = null;
    }

    // Asked after home, which shows the case of the game first when the page opens over the details.
    internal void Tick()
    {
        if (!Inside) return;
        open = true;
        var page = desk.Here;
        Beside = page.Rows != null && !page.Wide && Look.ObjectFits(Look.TextFactor);
        var game = desk.List.Count > 0 ? desk.List.Current : null;
        var console = game == null ? Consoles.Pc : Consoles.CaseOf(game);
        var item = !Beside ? StageItem.Light(console, game) : page.Subject ?? (desk.Layer == null ? null : desk.Page.Subject) ?? StageItem.Case(console, game);
        // What belongs to no game stands in the light of the selected one, like everything else here.
        if (item is { Game: null, Console: "" }) item = item with { Console = console, Game = game };
        int now = page.Rows?.Selected ?? 0, direction = now < row ? -1 : 1;
        row = now;
        desk.Row.ShowStage(rest.Of(item, System.Environment.TickCount64), direction, desk.Settings.ReducedMotion, Beside);
        desk.Row.Stage.Tick(desk.Seen);
        if (!desk.Probe) return;
        long time = Stopwatch.GetTimestamp();
        if (last != 0) frames.Add(Stopwatch.GetElapsedTime(last, time).TotalMilliseconds);
        last = time;
    }

    // As in WorldsPage: how long each picture took.
    private readonly List<double> frames = [];
    private long last;

    private void Write()
    {
        if (frames.Count > 0) File.AppendAllLines(Path.Combine(desk.Folder, "list-room.csv"), frames.Select(ms => ms.ToString("F1", CultureInfo.InvariantCulture)));
        frames.Clear();
        last = 0;
    }
}
