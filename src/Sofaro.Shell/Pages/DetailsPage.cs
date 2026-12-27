using Sofaro.Application.Saves;
using Sofaro.Core;
using Sofaro.Integrations.Achievements;

namespace Sofaro.Shell;

// One game: what is known about it, its text and the way to its trailer.
internal sealed class DetailsPage(Desk desk, Details paint, Chapters below, GameTrailers trailers, AchievementWork work, AchievementsPage achievements, UpdateWork updates) : IScreen
{
    private static readonly (HintKey, string)[] ReadHints = [(HintKey.Accept, "Read"), (HintKey.Back, "Back"), (HintKey.Details, "Options"), (HintKey.Section, "Previous / next game")],
        ReadHintsAlone = ReadHints[..3], PageHints = [(HintKey.Scroll, "Scroll"), (HintKey.Back, "Back")], OnePageHints = PageHints[1..],
        AskHints = [(HintKey.Accept, "Answer"), .. ReadHints[1..]], AskHintsAlone = AskHints[..3], WatchHints = [(HintKey.Accept, "Watch"), .. ReadHints[1..]], WatchHintsAlone = WatchHints[..3];
    private static readonly (HintKey, string)[][] StageHints = [.. new[] { "Sound off", "Sound on" }.SelectMany(sound => new[] { "Pause", "Go on" }
        .Select(pause => new (HintKey, string)[] { (HintKey.Accept, pause), (HintKey.Back, "Back"), (HintKey.Details, sound), (HintKey.Change, "10 seconds") }))],
        ClipHints = [.. StageHints[..2].Select(all => all.Where(hint => hint.Item1 != HintKey.Details).ToArray())],
        PictureHints = [.. new[] { "Pause", "Go on" }.Select(pause => new (HintKey, string)[] { (HintKey.Accept, pause), (HintKey.Back, "Back"), (HintKey.Change, "Picture") })];
    private static readonly (HintKey, string)[] ListHints = [(HintKey.Accept, "Open"), .. ReadHints[1..]], ListHintsAlone = ListHints[..3];
    private static readonly (HintKey, string)[] OpeningHints = [(HintKey.Back, "Cancel")];
    private (string Game, LaunchState State, string? Message, bool Stop, StartProblem? Problem, bool Warned, PlayTime? Played, string? Backup, string? Achievements, GameText? Text, string? Length, long Minute, GameUpdate? Update)? content;
    private GameDetails? described;
    // The chapters below the first view. Number: the one that is open, -1 is the first view itself. Pick: the chosen game in "More like this".
    private readonly ChapterWork reads = new(desk);
    private GameChapter[] chapters = [];
    // Everything the chapters are made of that can come later than the page. The first view does not tell them apart: the same numbers can come once more with
    // their pictures, and the same update with its notes.
    private readonly record struct Made(ChapterWork.Read Read, GameDetails Content, PlayTime? Played, GameAchievements? All, GameUpdate? Update);
    private Made? built;
    private int number = -1, pick;
    private IReadOnlyDictionary<string, string> covers = new Dictionary<string, string>(); // The files, by the ids of the games in "More like this".
    // Without "Next" where nothing follows. Kept, because the same hints are the same object until something changes.
    private static readonly Dictionary<ChapterKind, (HintKey, string)[]> lastHints = [];
    private static (HintKey, string)[] HintsOf(ChapterKind kind, bool last)
    {
        if (!last) return ChapterOpens[kind];
        if (!lastHints.TryGetValue(kind, out var hints)) lastHints[kind] = hints = [.. ChapterOpens[kind].Where(hint => hint.Item1 != HintKey.Scroll)];
        return hints;
    }

    // The pictures of the achievements that the chapter shows are loaded while it is open, as those of the list are.
    // Asked again when the list has changed meanwhile: a quick player is here before anybody has said where the pictures lie.
    private (AchievementLook Look, GameAchievements? All, CancellationTokenSource Stop, Task Run)? loading;
    private void Pictures()
    {
        var look = Chapter is { Kind: ChapterKind.Achievements } ? work.Look : null;
        if (loading is { } now && !ReferenceEquals(now.Look, look))
        {
            now.Stop.Cancel();
            loading = null;
        }
        if (look == null) return;
        look.Want([.. Chapter!.Earned.Select(one => one.Id)]);
        if (loading is { } last && (!last.Run.IsCompleted || ReferenceEquals(last.All, look.Now?.All))) return;
        CancellationTokenSource stop = new();
        loading = (look, look.Now?.All, stop, AchievementWork.Quiet(look.LoadPictures(work.MayAsk, stop.Token, work.MayLook)));
    }

    internal void End() => below.End();

    private GameChapter? Chapter => number >= 0 && number < chapters.Length ? chapters[number] : null;
    private static readonly (HintKey, string)[] ChapterHints = [(HintKey.Scroll, Say.It("Next")), (HintKey.Back, "Back"), (HintKey.Details, "Options")];
    private static readonly Dictionary<ChapterKind, (HintKey, string)[]> ChapterOpens = new()
    {
        [ChapterKind.Achievements] = [(HintKey.Accept, Say.It("All achievements")), .. ChapterHints], [ChapterKind.Here] = [(HintKey.Accept, "Options"), .. ChapterHints[..2]],
        [ChapterKind.Alike] = [(HintKey.Accept, "Open"), (HintKey.Change, Say.It("Another game")), .. ChapterHints], [ChapterKind.Time] = ChapterHints, [ChapterKind.About] = ChapterHints, [ChapterKind.Update] = [(HintKey.Accept, "Options"), .. ChapterHints[..2]]
    };
    private readonly AboutReader reader = new();
    private bool logos;
    private bool opens; // There is a list behind the row "Achievements".
    private (LibraryView View, string Game, GameText? Text, string? Length)? about;

    internal string? Title => paint.Title;
    public string Trace => "Details," + (trailers.Stage.State != TrailerState.Closed ? $"trailer/{trailers.Stage.State}" : Chapter is { } chapter ? $"chapter/{chapter.Kind}" : reader.Reading ? $"reader/{reader.Top}" : reader.Chosen ? "text" : reader.Row ? "achievements" : reader.Trailer ? "button" : "");
    public (HintKey Key, string Label)[]? Hints => trailers.Stage switch
    {
        { State: TrailerState.Starts } => OpeningHints,
        { OnStage: true, Kind: TrailerKind.Pictures } stage => PictureHints[stage.State == TrailerState.Plays ? 0 : 1],
        { OnStage: true, Kind: TrailerKind.Clip } stage => ClipHints[stage.State == TrailerState.Plays ? 0 : 1],
        { OnStage: true } stage => StageHints[(stage.State == TrailerState.Plays ? 0 : 1) + (stage.Sound ? 0 : 2)],
        { State: TrailerState.Opening } => OpeningHints,
        _ when Chapter is { } chapter => HintsOf(chapter.Kind == ChapterKind.Achievements && !opens ? ChapterKind.Time : chapter.Kind, number + 1 >= chapters.Length),
        _ when reader.Row => desk.List.Count > 1 ? ListHints : ListHintsAlone,
        _ when reader.Trailer => desk.List.Count > 1 ? WatchHints : WatchHintsAlone,
        _ when reader.Reading => paint.Last > 0 ? PageHints : OnePageHints,
        _ when reader.Chosen && described is { Asks: true } => desk.List.Count > 1 ? AskHints : AskHintsAlone,
        _ when reader.Chosen => desk.List.Count > 1 ? ReadHints : ReadHintsAlone,
        _ => null
    };

    public bool Input(Commands command, long at)
    {
        if (trailers.Stage.State == TrailerState.Closed && ChapterInput(command, at)) return true;
        if (TextInput(command)) return true;
        if (command.Options) desk.OpenOptions();
        else if (command.Art) desk.OpenArt();
        else if (command.Page != 0)
        {
            var before = desk.List.Index;
            desk.Step(() => desk.List.Move(command.Page));
            if (desk.List.Index != before)
            {
                Reset();
                desk.Files.Ask(desk.List.Current);
                if (desk.Probe) desk.Measures?.Change("page", at, desk.List.Count);
            }
        }
        else if (command.Back)
        {
            desk.Show(desk.Under);
            desk.Home.DrawList(animate: true);
        }
        else return false;
        return true;
    }

    public void Open() => Close();
    public void Close()
    {
        Reset();
        work.Leave();
        reads.Leave();
        below.Show(null);
        updates.Leave();
        desk.Traces.Shown = null;
    }

    internal void Cover()
    {
        bool covered = trailers.Stage.OnStage || ReferenceEquals(desk.Layer, achievements);
        paint.Covered = covered || Chapter != null;
        bool here = !covered && desk.Screen == AppScreen.Details && desk.Quick.View == null && desk.Flow.State == LaunchState.Browsing && !reader.Reading;
        below.Show(here ? Chapter : null, described?.Title ?? "", number, here ? chapters.Length : 0, pick, one => work.Look?.Picture(one) ?? one.Icon, id => covers.GetValueOrDefault(id));
        Pictures();
    }

    // Another game or another page is shown.
    private void Reset()
    {
        reader.Reset();
        trailers.Stage.Forget();
        (number, pick, chapters, built) = (-1, 0, [], null);
    }

    // Down from the last thing of the first view leads into the chapters, up from the first of them back. True when the press was for them.
    private bool ChapterInput(Commands command, long at)
    {
        if (Chapter is not { } chapter)
        {
            if (command.Direction <= 0 || reader.Reading || chapters.Length == 0 || desk.Flow.State != LaunchState.Browsing || !reader.AtEnd(paint.More, opens)) return false;
            (number, pick) = (0, 0);
            return true;
        }
        if (command.Direction != 0) (number, pick) = (Math.Min(number + command.Direction, chapters.Length - 1), 0);
        else if (command.Back) number = -1;
        else if (command.Change != 0 && chapter.Kind == ChapterKind.Alike) pick = Math.Clamp(pick + command.Change, 0, chapter.Games.Length - 1);
        else if (command.Accept && chapter.Kind == ChapterKind.Alike)
        {
            // Among all games: it can be missing in the list that is open.
            if (!desk.List.Open(new("home", "all", GameLists.All, chapter.Games[pick].Id, 0))) desk.Felt(Feel.Refused);
            else
            {
                Reset();
                Enter(at);
            }
            desk.Release();
        }
        else if (command.Accept && chapter.Kind == ChapterKind.Achievements && opens) achievements.Enter();
        else if (command.Accept && chapter.Kind is ChapterKind.Here or ChapterKind.Update) desk.OpenOptions();
        // Nothing starts from here: the button "Play" is not on the screen.
        else return command.Accept || command.Change != 0;
        return true;
    }

    // Title, console and genre can be new.
    internal void Changed() => content = null;

    // Up, down, A and B belong to the description first. True when the press was for it.
    private bool TextInput(Commands command)
    {
        if (command.Direction != 0) reader.Move(command.Direction, paint.More, paint.Last, opens);
        else if (command.Change != 0) reader.Side(command.Change, trailers.HasTrailer);
        else if (command.Accept && reader.Chosen && described is { Asks: true }) desk.OpenNames();
        else if (command.Accept && reader.Row) achievements.Enter();
        else if (command.Accept && reader.Trailer && trailers.HasTrailer) trailers.Open();
        else if (command.Back ? reader.Back() : command.Accept && !reader.Reading && reader.Accept())
        {
            // What is still held does nothing on the other page.
            desk.Release();
        }
        else return reader.Reading;
        return true;
    }

    internal void Enter(long input)
    {
        if (desk.List.Count == 0) return;
        desk.List.Keep();
        desk.Show(AppScreen.Details);
        desk.Files.Ask(desk.List.Current);
        desk.Measures?.Change("details", input, desk.List.Count);
        desk.Home.DrawList(animate: true);
    }

    // Built again only when something on the screen or the minute changes.
    internal void Draw(string? message, PlayTime? played, bool stop)
    {
        // The quick menu of a running game covers it.
        // So does the picture while a game starts.
        if (desk.Screen != AppScreen.Details || desk.List.Count == 0 || desk.Quick.View != null || desk.Flow.State is LaunchState.Launching or LaunchState.StartSlow)
        {
            content = null;
            reader.Reset();
            // Once. This runs in every picture of the other pages too, and one of them shows logos itself.
            if (logos) desk.Logos.Left();
            logos = false;
            number = -1;
            below.Show(null);
            paint.Show(null);
            return;
        }
        var game = desk.List.Current;
        var problem = desk.HeldNow ?? desk.Unpacking ?? (desk.AwayNow == null ? desk.Files.Problem : null);
        bool again = desk.HeldNow is { MayRun: true } || desk.HeldNow == null && problem is { } told && desk.Why.Warned == (game.Id, told.Text);
        var known = work.Of(game.Id);
        var earned = known?.Row;
        // The list can be gone after a search or a game.
        opens = known is { Opens: true } && desk.Flow.State == LaunchState.Browsing;
        if (!opens) reader.NoList();
        var backup = desk.Saves?.Status(game.Id) is { } save ? SaveTexts.Last(save.Last, save.Waiting, DateTimeOffset.Now, TimeZoneInfo.Local, desk.Games.IsEmulated(game)) : null;
        if (about is not { } kept || !ReferenceEquals(kept.View, desk.Games.View) || kept.Game != game.Id)
        {
            about = (desk.Games.View, game.Id, desk.Games.View.Text(game.Id), desk.Games.View.Length(game.Id) is var (main, everything) ? PlayTexts.Takes(main, everything) : null);
            trailers.Of(game.Id);
        }
        trailers.See(game.Id);
        bool there = trailers.HasTrailer && desk.Settings.Trailers != TrailerMode.Off && desk.Flow.State == LaunchState.Browsing;
        if (!there) reader.NoTrailer();
        // A start needs the button. The reader closes for it.
        if (desk.Flow.State != LaunchState.Browsing) reader.Reset();
        message = trailers.Stage.Problem(System.Environment.TickCount64) ?? message;
        // Sofaro does not know which game it is, so it asks where the description would be.
        var question = NamesList.Question(desk.Games.Names?.Of(game.Id));
        var text = question == null ? about!.Value.Text : (about!.Value.Text ?? new("english")) with { Description = question, Credit = null };
        var next = (game.Id, desk.Flow.State, message, stop, problem, again, played, backup, earned, text, about.Value.Length, System.Environment.TickCount64 / 60_000, updates.Of(game.Id) ?? desk.Games.UpdateOf(game.Id));
        if (content != next || described == null) described = GameDetails.Of(game, desk.Under == AppScreen.Shelf ? desk.List.ConsoleFilter ?? "Shelf" : "Home", played, desk.Flow.State, message,
            stop, problem, DateTimeOffset.Now, TimeZoneInfo.Local, again, backup, earned, text, about.Value.Length) with { Asks = question != null, Update = next.Item13?.Row };
        content = next;
        var read = desk.Flow.State == LaunchState.Browsing ? reads.Of(game) : null;
        if (read != null && new Made(read, described, played, known?.All, next.Item13) is var made && built != made)
        {
            built = made;
            covers = read.Covers;
            var open = Chapter?.Kind;
            var chosen = Chapter?.Games.ElementAtOrDefault(pick).Id;
            chapters = GameChapters.Of(new(game.Id, described.Title, game.Original ?? game.Console, played, read.Sessions, desk.Games.View.Length(game.Id), about.Value.Text, desk.Games.View.Age(game.Id),
                known?.All is { Total: { } total, UnlockedCount: { } count } ? (count, total) : null, backup == null ? read.Place : [.. read.Place, (Say.It("Last backup"), backup)], read.Alike) { Update = next.Item13, List = known?.All?.List ?? [] }, DateTimeOffset.Now, TimeZoneInfo.Local);
            // Something new can come in between while the player reads: the same chapter stays open.
            if (open is { } kind) number = Array.FindIndex(chapters, one => one.Kind == kind);
            // An import can take games out of the list or put others before the chosen one. It stays on its game, or on one that is there.
            var games = Chapter?.Games ?? [];
            pick = Array.FindIndex(games, one => one.Id == chosen) is >= 0 and var at ? at : Math.Clamp(pick, 0, Math.Max(0, games.Length - 1));
        }
        if (desk.Flow.State != LaunchState.Browsing) number = -1;
        logos = true;
        var (logo, waits) = desk.Logos.For(game.Id, desk.Settings.GameLogos ? desk.Games.Logo(game.Id, desk.Settings.LookUpGames) : null, System.Environment.TickCount64);
        paint.Logo(logo, waits);
        paint.Show(described, reader.Chosen, reader.Reading ? reader.Top : null, !there ? TrailerButton.None : trailers.Stage.Loading(System.Environment.TickCount64) ? TrailerButton.Loading
            : reader.Trailer ? TrailerButton.Chosen : TrailerButton.There, !trailers.HasVideo, reader.Row);
        // The text can be gone or fit now, for example after an import.
        if (!paint.More && reader.Chosen) reader.Reset();
    }
}
