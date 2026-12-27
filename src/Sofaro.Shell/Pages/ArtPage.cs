using Sofaro.Core;

namespace Sofaro.Shell;

// One game over the whole screen, with the right stick from home, the shelf or the details. Left and right go through the same list, A plays.
internal sealed class ArtPage(Desk desk, ArtScreen paint) : IScreen, IDisposable
{
    private readonly ArtPictures pictures = new(desk.Folder);
    private static readonly (HintKey, string)[] hints = [(HintKey.Accept, "Play"), (HintKey.Details, "Details"), (HintKey.Back, "Back")],
        letterHints = [.. hints[..2], (HintKey.Letter, "Letter"), hints[2]], tenHints = [.. hints[..2], (HintKey.Letter, "10 games"), hints[2]];
    private AppScreen from = AppScreen.Home;
    private long last;
    private (LibraryView View, string Game, string Said, long Minute, ArtText Text)? text; // Made anew only when one of these has changed.

    public string Trace => $"Art,{(desk.List.Count == 0 ? "" : desk.List.Current.Id)}";
    public (HintKey Key, string Label)[]? Hints => desk.Hints.Current == Hint.Keyboard ? hints : desk.List.Alphabetical ? letterHints : tenHints;

    // A game that starts belongs on home, and nothing behind this moves.
    public bool Covers => true;

    internal void Enter()
    {
        if (desk.List.Count == 0) return;
        from = desk.Screen;
        desk.Show(AppScreen.Art);
    }

    public void Open()
    {
        paint.Open();
        last = 0;
        Tick();
    }

    public void Close()
    {
        paint.Close();
        pictures.Forget();
        desk.Logos.Left();
        text = null;
    }

    public bool Input(Commands command, long at)
    {
        if (command.Back || command.Art)
        {
            if (from == AppScreen.Details) desk.OpenDetails(at);
            else desk.Show(from);
        }
        else if (command.Details) desk.OpenDetails(at);
        else if (command.Direction != 0) desk.Step(() => desk.List.Move(command.Direction));
        else if (command.Jump != 0) desk.Step(() => desk.List.Far(command.Jump));
        else return false; // A starts the game, as on home.
        return true;
    }

    public void Tick()
    {
        // The library can lose its last game while the page is open.
        if (desk.List.Count == 0)
        {
            desk.Show(AppScreen.Home);
            return;
        }
        long now = System.Environment.TickCount64;
        var (game, view) = (desk.List.Current, desk.Games.View);
        if (pictures.Tick(game.Id, desk.Games.Art(game.Id, desk.Settings.LookUpGames), [.. view.Parts(game.Id)], paint.Room, now) && pictures.Ready is { } ready) paint.Show(ready.Texture, ready.Full, desk.Settings.ReducedMotion);
        paint.Tick(last == 0 ? 0 : (now - last) / 1000f);
        last = now;
        var (logo, waits) = desk.Logos.For(game.Id, desk.Settings.GameLogos ? desk.Games.Logo(game.Id, desk.Settings.LookUpGames) : null, now);
        if (text is not { } known || !ReferenceEquals(known.View, view) || (known.Game, known.Said, known.Minute) != (game.Id, desk.Said, now / 60_000))
        {
            var played = PlayTime.With(desk.Sessions.Played(DateTimeOffset.Now, view.Parts(game.Id)), view.Before(game.Id), DateTimeOffset.Now);
            var about = GameDetails.Of(game, "", played, desk.Flow.State, desk.Said == "" ? null : desk.Said, false, null, DateTimeOffset.Now, TimeZoneInfo.Local, text: view.Text(game.Id));
            text = known = (view, game.Id, desk.Said, now / 60_000, new(about.Title.ReplaceLineEndings(" "),
                AboutTexts.Line(about.Console, about.Text?.Released, about.Genre, false, Look.ArtLine, paint.Wide), about.Line.ReplaceLineEndings(" ")));
        }
        paint.Say(known.Text, logo, waits);
    }

    public void Dispose() => pictures.Dispose();
}
