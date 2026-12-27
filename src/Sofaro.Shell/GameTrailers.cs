using Godot;
using Sofaro.Core;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// The trailer and the pictures of the game that details show: where they come from, and what the stage wants done.
internal sealed class GameTrailers : IDisposable
{
    private readonly Desk desk;
    internal TrailerStage Stage { get; private set; }
    // Made with the first trailer. Every start would pay for them, and most show none. Their place in the order of drawing is kept.
    private readonly Control stagePlace = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private Func<TrailerScreen> makeTrailers = null!;
    private Func<PictureScreen> makePictures = null!;
    private Func<WebScreen> makeWeb = null!;
    private WebScreen? webMade;
    private WebScreen web => webMade ??= makeWeb();
    private System.Threading.Tasks.Task<bool>? webThere; // Asked when the first game needs it.
    private TrailerScreen? trailersMade;
    private PictureScreen? picturesMade;
    private TrailerScreen trailers => trailersMade ??= makeTrailers();
    private PictureScreen pictures => picturesMade ??= makePictures();
    internal bool NoneOpen => (trailersMade?.Free ?? true) && (webMade?.Free ?? true);
    // A browser takes a moment longer to go than a file.
    internal int LongestClose => webMade?.Free == false ? 1000 : 200;
    private (string Game, Integrations.Covers.PictureNames? Names, bool Online)? seen;
    private string? trailerFile, trailerKept, trailerSteam, trailerTube, trailerClip; // Of the game that details show, null without one.
    internal bool NoWeb => webThere is { IsCompletedSuccessfully: true, Result: false };
    internal bool HasVideo => trailerFile != null || trailerKept != null || SteamAllowed || TubeAllowed;
    private bool TubeAllowed => trailerTube != null && desk.Settings.LookUpGames && desk.Games.MayLookUp && HasWeb() && WebScreen.Fits(stagePlace);
    internal bool HasTrailer => HasVideo || hasPictures || trailerClip != null || art != null;
    private bool hasPictures;
    private string? art; // The large picture, only for a game that has nothing else to watch.
    private readonly WebRefusals refusals = new();
    private bool SteamAllowed => trailerSteam != null && desk.Settings.LookUpGames && desk.Games.MayLookUp;

    internal GameTrailers(Desk desk, Control parent, Look.Fonts fonts)
    {
        this.desk = desk;
        Stage = new(desk.Settings.TrailerSound);
        parent.AddChild(stagePlace);
        stagePlace.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        makeTrailers = () =>
        {
            var made = new TrailerScreen(stagePlace, fonts, desk.Folder, silent: desk.Probe);
            made.Sound(Stage.Sound);
            return made;
        };
        makePictures = () => new(stagePlace, fonts, desk.Folder);
        makeWeb = () => new(stagePlace, fonts, desk.Folder, silent: desk.Probe);
    }

    // Something is new about the game that details show.
    internal void Of(string game) => (trailerFile, trailerSteam, trailerTube, trailerClip) =
        (desk.Games.View.Trailer(game), desk.Games.View.SteamTrailer(game), desk.Games.View.YouTube(game) is { } video && !refusals.Has(video, System.Environment.TickCount64) ? video : null, desk.Games.View.Clip(game));

    // Every frame.
    internal void See(string game)
    {
        if (Stage.State != TrailerState.Closed) return;
        trailerKept = desk.Games.KeptTrailer(game);
        var names = desk.Games.View.Pictures(game);
        // The names come from a worker, the files are asked once for each game.
        if (seen != (game, names, desk.Settings.LookUpGames)) (seen, hasPictures) = ((game, names, desk.Settings.LookUpGames), names != null && desk.Settings.LookUpGames && desk.Games.MayLookUp || Integrations.Covers.GamePictures.Has(desk.Folder, game));
        // It can come while the player looks at the game. Loaded for the page of the large picture too, so it is most often there.
        bool waits = trailerTube != null && webThere is not { IsCompleted: true }; // Nobody knows yet whether its video can be shown.
        art = HasVideo || waits || hasPictures || trailerClip != null ? null : desk.Games.Art(game, desk.Settings.LookUpGames);
    }

    internal void Open() => Order(Stage.Open(System.Environment.TickCount64,
        [.. trailerFile != null ? new[] { TrailerKind.File } : [], .. trailerKept != null ? new[] { TrailerKind.Kept } : [], .. SteamAllowed ? new[] { TrailerKind.Steam } : [], .. TubeAllowed ? new[] { TrailerKind.YouTube } : [], .. hasPictures || art != null ? new[] { TrailerKind.Pictures } : [], .. trailerClip != null ? new[] { TrailerKind.Clip } : []]));

    private bool HasWeb()
    {
        webThere ??= System.Threading.Tasks.Task.Run(() => OperatingSystem.IsWindows() && WebVideo.Available());
        return webThere is { IsCompletedSuccessfully: true, Result: true };
    }

    internal void Press(Commands command)
    {
        var order = Stage.Press(command);
        Order(order);
        if (command != default) desk.Felt(order == TrailerOrder.None ? Feel.Refused : command.Feels);
    }

    // What the stage wants done. Every way in and out goes through here.
    internal void Order(TrailerOrder order)
    {
        switch (order)
        {
            case TrailerOrder.Start when Stage.Kind == TrailerKind.YouTube:
                trailersMade?.Close();
                web.Start(trailerTube!, Stage.Sound);
                break;
            case TrailerOrder.Start when Stage.Kind == TrailerKind.Pictures:
                trailersMade?.Close();
                webMade?.Close();
                pictures.Start(desk.List.Current.Id, desk.Games.View.Covers(desk.List.Current.Id), desk.Games.View.Pictures(desk.List.Current.Id), desk.Settings.LookUpGames && desk.Games.MayLookUp, desk.Settings.ReducedMotion,
                    art ?? desk.Games.Art(desk.List.Current.Id, desk.Settings.LookUpGames));
                break;
            case TrailerOrder.Start when Stage.Kind == TrailerKind.Kept: trailers.StartKept(open => desk.Games.Keep?.Open(trailerKept!, open)); break;
            case TrailerOrder.Start when Stage.Kind == TrailerKind.Steam: trailers.StartSteam(trailerSteam!); break;
            case TrailerOrder.Start when Stage.Kind == TrailerKind.Clip:
                picturesMade?.Close();
                webMade?.Close();
                trailers.Start(trailerClip!);
                break;
            case TrailerOrder.Start: trailers.Start(trailerFile!); break;
            case TrailerOrder.Close:
                trailersMade?.Close();
                picturesMade?.Close();
                webMade?.Close();
                // What is still held does nothing on the details.
                desk.Release();
                break;
            case TrailerOrder.Earlier or TrailerOrder.Later when Stage.Kind == TrailerKind.Pictures: pictures.Jump(order == TrailerOrder.Later ? 1 : -1); break;
            case TrailerOrder.Earlier or TrailerOrder.Later when Stage.Kind == TrailerKind.YouTube: web.Jump(order == TrailerOrder.Later ? 10 : -10); break;
            case TrailerOrder.Earlier: trailers.Jump(-10); break;
            case TrailerOrder.Later: trailers.Jump(10); break;
            case TrailerOrder.Sound:
                if (Stage.Kind == TrailerKind.YouTube) web.Sound(Stage.Sound);
                trailersMade?.Sound(Stage.Sound);
                desk.Store.Change(desk.Settings with { TrailerSound = Stage.Sound });
                break;
        }
    }

    internal void Tick(bool here)
    {
        if (Stage.State == TrailerState.Closed) return;
        long now = System.Environment.TickCount64;
        // Something else needs the screen, or its game is gone.
        if (desk.Screen != AppScreen.Details || desk.Flow.State != LaunchState.Browsing || (Stage.Kind switch { TrailerKind.Pictures => "", TrailerKind.Steam => trailerSteam, TrailerKind.Kept => trailerKept, TrailerKind.YouTube => trailerTube, TrailerKind.Clip => trailerClip, _ => trailerFile }) == null || desk.Quick.View != null) Order(Stage.Close());
        else if (!here) Order(Stage.Interrupt());
        if (Stage.State == TrailerState.Closed) return;
        if (Stage.Kind == TrailerKind.Kept && trailers.Damaged) desk.Games.Keep?.Drop(trailerKept!);
        var name = desk.List.Current.Title ?? desk.List.Current.Id;
        bool shows = Stage.Kind == TrailerKind.Pictures;
        bool tube = Stage.Kind == TrailerKind.YouTube;
        Order(shows ? pictures.Tick(Stage, name, now) : tube ? web.Tick(Stage, name, now) : trailers.Tick(Stage, name, now));
        // Shown stays true once it was seen. A trailer that is paused proves nothing about YouTube.
        if (tube && web.Shown && Stage.State == TrailerState.Plays)
            foreach (var (game, video) in refusals.Played(web.Video, now)) desk.Games.View.RefuseYouTube(game, video);
        if (tube && (web.Refused || web.Unsure) && trailerTube != null)
        {
            if (refusals.Add(desk.List.Current.Id, web.Video, web.Refused, now)) desk.Games.View.RefuseYouTube(desk.List.Current.Id, web.Video);
            trailerTube = null;
        }
        if (shows && pictures.None) desk.Games.View.NoPictures(desk.List.Current.Id);
        Order(Stage.Tick(now));
    }

    public void Dispose()
    {
        picturesMade?.Close(); // Its worker still makes pictures of Godot.
        trailersMade?.Close();
        webMade?.Delete();
    }
}
