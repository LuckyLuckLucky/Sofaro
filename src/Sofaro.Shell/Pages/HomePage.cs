using System.Diagnostics;
using Sofaro.Core;

namespace Sofaro.Shell;

// Home and the shelf: one row of games, a list of all consoles or of one.
internal sealed class HomePage(Desk desk, Home home, KeyPage keys) : IScreen, IDisposable
{
    private (string? Running, Selection? Selected, LibrarySnapshot? Library, WebApp? App) checkedFor;

    private readonly LoneButton view = new();
    private int sessions; // How many the lists know.
    private DateOnly today;
    private bool began; // A game starts.

    // The button "Details" is selected and not "Play". Another game begins with "Play" again.
    private bool Beside
    {
        get => home.Beside;
        set => home.Beside = value;
    }

    // The title of a running game that is not in the list.
    internal string? Apart { get; private set; }

    public string Trace => $"{desk.Screen},{(desk.Screen == AppScreen.Home && desk.Offered.Open ? "offer" : "")}{(desk.Screen == AppScreen.Home && Beside ? "details" : "")}";

    public bool Input(Commands command, long at)
    {
        var list = desk.List;
        if (command.Change != 0 && list.Count > 0) Beside = command.Change > 0;
        else if (command.Accept && Beside && list.Count > 0) desk.OpenDetails(at);
        else if (command.OpenShelf && list.Query == "") OpenShelf(at);
        else if (command.Console != 0)
        {
            var was = list.Place;
            Turn(() => list.NextConsole(command.Console), at);
            if (!ReferenceEquals(was, list.Place)) home.Turned(HintKey.Section);
        }
        else if (command.Details) desk.OpenDetails(at);
        else if (command.Art && list.Count > 0) desk.OpenArt();
        else if (command.Find) keys.OpenSearch();
        else if (command.Back)
        {
            if (list.Query != "")
            {
                Search("", at);
            }
            else if (desk.Screen == AppScreen.Shelf)
            {
                desk.Show(AppScreen.Home);
                desk.Measures?.Change("filter", at, list.Count);
            }
            else desk.Show(desk.HasWorlds ? desk.Before : AppScreen.Menu);
        }
        else if (command.Direction != 0 || command.Jump != 0)
        {
            desk.Step(() =>
            {
                if (command.Jump != 0) list.Far(command.Jump);
                else list.Move(command.Direction);
            });
            // Not "at": the controller is read later in the picture, and a press can come in between.
            if (desk.Probe && desk.Displayed != list.Selection) desk.Moved = Stopwatch.GetTimestamp();
            DrawList(desk.Displayed != null && command.Jump == 0);
            if (command.Jump != 0) desk.Measures?.Change("jump", at, list.Count);
        }
        else return false;
        return true;
    }

    // View goes through the lists.
    public void Read(Buttons held, long at)
    {
        if (!view.Frame(desk.Usable && !keys.Blocks, held.Released, held.OnlyView)) return;
        var (before, was) = (desk.Place, desk.List.Place);
        Turn(() => desk.List.NextList(1), at);
        if (!ReferenceEquals(was, desk.List.Place)) home.Turned(HintKey.List);
        desk.Felt(before == desk.Place ? Feel.Refused : Feel.Move);
    }

    public void Open()
    {
        view.Reset();
        Beside = false;
    }
    public void Interrupt() => view.Reset();

    // Another console or list. Nothing slides: it is another row.
    internal void Turn(Func<bool> next, long at)
    {
        desk.Step(() => { if (next()) desk.List.Save(); });
        desk.Measures?.Change("filter", at, desk.List.Count);
        desk.Displayed = null;
        DrawList();
    }

    // The place Sofaro begins with. The first lists were made on the worker that read the library, so this only chooses one.
    internal void Begin()
    {
        (sessions, today) = (desk.Sessions.History.Sessions, DateOnly.FromDateTime(DateTime.Now));
        desk.List.Begin(desk.Settings.StartWith, () => (desk.Games.View.Hours(desk.Sessions.History), DateTimeOffset.Now, TimeZoneInfo.Local));
    }

    // Right after a game, and after midnight: some lists count the days.
    private void Follow()
    {
        if (desk.Sessions.History.Sessions is var now && now != sessions)
        {
            sessions = now;
            desk.List.PlayedAgain();
            desk.Displayed = null;
        }
        if (desk.Flow.State != LaunchState.Browsing || DateOnly.FromDateTime(DateTime.Now) is var day && day == today || desk.Games.View.Library.Games.Length == 0) return;
        today = DateOnly.FromDateTime(DateTime.Now);
        desk.Games.Refresh();
    }

    // The same row in 3D.
    internal void OpenShelf(long input = 0)
    {
        if (desk.List.Count == 0) return;
        desk.Show(AppScreen.Shelf);
        if (input != 0) desk.Measures?.Change("filter", input, desk.List.Count);
    }

    // Only selects it.
    internal void Random()
    {
        desk.Step(() => desk.List.Random(System.Random.Shared));
        DrawList();
    }

    internal void Search(string query, long input)
    {
        desk.List.Search(query);
        desk.Measures?.Change("search", input, desk.List.Count);
        // _Process binds only the newest result once per frame, even for a burst of keys.
        desk.Displayed = null;
    }

    internal void DrawList(bool animate = false)
    {
        Follow();
        var list = desk.List;
        // The same behind a page with an object of its own, once that stands there: a library that is read meanwhile would put the cases into it.
        if (desk.Screen is AppScreen.Worlds or AppScreen.Consoles or AppScreen.Apps || desk.Row.Stage.Open && desk.Here.HasObject)
        {
            // Nothing of home is drawn. The next page that needs the row draws it anew.
            desk.Displayed = list.Selection;
            return;
        }
        // The library is searched only when one of the three changes.
        var now = (desk.Flow.Playing?.Game, list.Selection, desk.Games.View.Library, desk.App);
        if (checkedFor != now)
        {
            checkedFor = now;
            var title = now.App?.Name ?? LibraryGames.RunningApart(now.Library, list, now.Game);
            if (title != Apart) desk.Displayed = null;
            Apart = title;
        }
        // While a game starts only its own case is there. In one step: the game can cover it in the next picture.
        bool starts = desk.Flow.State is LaunchState.Launching or LaunchState.StartSlow;
        if (starts != began)
        {
            began = starts;
            desk.Displayed = null;
            animate = false;
        }
        if (desk.Displayed == list.Selection) return;
        if (desk.Displayed?.Game != list.Selection.Game) Beside = false;
        desk.Displayed = list.Selection;
        desk.Games.LooksAt(list.Count == 0 ? [] : [.. Enumerable.Range(Math.Max(0, list.Index - Look.ShelfCases), Math.Min(list.Count, list.Index + Look.ShelfCases + 1) - Math.Max(0, list.Index - Look.ShelfCases))
            .OrderBy(i => Math.Abs(i - list.Index)).Select(i => list[i].Id)]);
        if (Apart != null)
        {
            // No case, because the row would show another game under Resume.
            desk.Row.Select(0, 0, false, Pose.Row);
            home.Select(Apart == "" ? "Game running" : Apart, 0, 1);
            return;
        }
        var pose = starts ? Pose.Details : desk.Screen switch { AppScreen.Shelf => Pose.Shelf, AppScreen.Details or AppScreen.Options => Pose.Details, _ => Pose.Row };
        desk.Row.Select(list.Index, list.Count, animate && !desk.Settings.ReducedMotion, pose);
        home.Select(list.Count == 0 ? list.Query == "" && list.ConsoleFilter == null ? "No games yet" : "No games match" : list.Current.Title ?? list.Current.Id, list.Index, list.Count, pose);
    }

    private readonly ArtPictures wall = new(desk.Folder, soft: true);

    // The world of the selected game on the wall behind it. Only a real large picture, a cover would be there twice.
    private void Wall()
    {
        if (desk.Screen is not (AppScreen.Home or AppScreen.Shelf or AppScreen.Details) || Look.HighContrast) return;
        // Nothing is selected, or a game runs that needs the memory: the wall gets empty.
        if (desk.List.Count == 0 || Apart != null || desk.Flow.State is LaunchState.Running or LaunchState.Recovered)
        {
            desk.Row.Wall(wall.Ready?.Texture, false);
            return;
        }
        var id = desk.List.Current.Id;
        wall.Tick(id, desk.Games.Art(id, desk.Settings.LookUpGames), [], Look.WallPicture, System.Environment.TickCount64);
        desk.Row.Wall(wall.Ready?.Texture, wall.Ready?.Of.Game == id);
    }

    // A game runs: the row gives its picture back, and the next one is read anew.
    internal void Rest() => wall.Forget();

    public void Dispose() => wall.Dispose();

    internal void DrawTools()
    {
        Wall();
        home.Back = !desk.HasWorlds ? "Menu" : desk.Before == AppScreen.Consoles ? "Consoles" : "Main menu";
        Tools();
    }

    private void Tools() => home.Where(desk.List.Place, desk.List.Query, desk.List.Alphabetical,
        desk.Screen == AppScreen.Home && desk.Flow.State == LaunchState.Browsing && desk.Offered.Open ? "Your games from Lumen are here: play time, covers and texts · in the menu" : "");
}
