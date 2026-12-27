using Godot;
using Sofaro.Application;
using Sofaro.Application.Saves;
using Sofaro.Core;
using Sofaro.Integrations.Achievements;
using Sofaro.Integrations.Emulation;
using Sofaro.Integrations.Facts;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Local;
using Sofaro.Integrations.Lookup;
using Sofaro.Integrations.Lumen;
using Sofaro.Integrations.Recomps;
using Sofaro.Integrations.Steam;
using Sofaro.Integrations.Stores;
using Sofaro.Integrations.Watch;
using Sofaro.Platform.Windows;
using Sofaro.Storage;

namespace Sofaro.Shell;

// The library as the screens see it at one moment. Made on a worker, never changed afterwards.
// The first one after the start is not whole: the first picture shows no genre, no text and no history from other ids.
internal sealed class LibraryView
{
    private readonly LibrarySnapshot library;
    private readonly FactsFile facts;
    private readonly PriorRows prior;
    private readonly bool first; // The first profile.
    private readonly Dictionary<string, PlayTime> before;
    private readonly Func<string, string> resolve;
    private readonly ILookup<string, string> joined, others;
    private readonly Dictionary<string, string> owners; // The game of an id from a time without its library.

    // First is the log of the games for the view of the first picture. Later ones get the hours on the main thread, which owns the log.
    // With an age limit a game is not there at all: not in a list, not in the search and not among the hidden ones.
    internal LibraryView(LibrarySnapshot library, FactsFile facts, PriorRows prior, PlayerProfile profile, Launchers hidden, IEnumerable<string> updates, PlayHistory? first = null)
    {
        All = library;
        library = library.Without(hidden);
        bool whole = first == null;
        (this.library, this.facts, this.prior) = (library, facts, prior);
        resolve = library.Resolver();
        // The hours from before Sofaro belong to the first profile.
        this.first = profile.Id == "";
        before = profile.Id == "" ? prior.PlayTimes(resolve) : [];
        joined = library.Aliases.ToLookup(a => resolve(a.OldId), a => a.OldId, StringComparer.Ordinal);
        others = whole ? GameIds.Others(All) : Array.Empty<string>().ToLookup(id => id);
        owners = others.SelectMany(game => game.Select(id => (Id: id, Game: game.Key))).ToDictionary(one => one.Id, one => one.Game, StringComparer.Ordinal);
        Hidden = profile.Limited ? [] : LibraryGames.Hidden(library);
        var shown = LibraryGames.Shown(library);
        if (profile.Limited)
        {
            var said = library.Options.Where(option => option.Name == AgeRating.Option).ToDictionary(option => option.GameId, option => option.Value, StringComparer.Ordinal);
            shown = [.. shown.Where(game => AgeRating.Fits(Age(game.Id), profile.MaxAge, AgeRating.Said(said.GetValueOrDefault(game.Id), Parts(game.Id).Select(part => said.GetValueOrDefault(part)))))];
        }
        var named = library.Games.Where(game => game.UserTitle != null).Select(game => game.Id).ToHashSet(StringComparer.Ordinal);
        var table = GameTable.Of(whole ? [.. shown.Select(game => facts.Fill(named.Contains(game.Id) ? game : facts.Spell(game), joined[game.Id]))] : shown);
        var lists = new GameLists(table, library, id => whole ? Length(id).Main : null, DateOnly.FromDateTime(DateTime.Now), profile.Favourites, updates.Select(resolve));
        Games = table with { Lists = first == null ? lists : lists.With(Hours(first), DateTimeOffset.Now, TimeZoneInfo.Local) };
    }

    internal LibrarySnapshot Library => library;
    internal LibrarySnapshot All { get; } // With the games of the hidden launchers. For everything that asks what lies on the disk.
    internal bool Imported => prior.Imported;
    internal bool TookOver => prior.Play.Length > 0;
    internal GameTable Games { get; }
    internal (string Id, string Title)[] Hidden { get; }

    // What the lists know about the hours, the same that details shows.
    internal Dictionary<string, Played> Hours(PlayHistory history) => Played.Of(history, id => owners.GetValueOrDefault(id) ?? resolve(id), before, DateTimeOffset.Now);

    internal string Resolve(string id) => resolve(id);

    // The game of an id from the log.
    internal string Owner(string id) => owners.GetValueOrDefault(id) ?? resolve(id);

    // Hours from before Sofaro, which have no day. Also of games that are not here: they were played all the same.
    internal IReadOnlyDictionary<string, TimeSpan> Undated => before.Where(one => one.Value.Total != null).Select(one => (Id: one.Key, Total: one.Value.Total!.Value))
        .Concat(Waiting.Where(game => game.Seconds > 0).Select(game => (Id: Waits + game.Id, Total: TimeSpan.FromSeconds(game.Seconds)))).ToDictionary(one => one.Id, one => one.Total, StringComparer.Ordinal);

    // Those of the first profile, like all hours from before Sofaro.
    private IEnumerable<PriorGame> Waiting => first ? prior.Waiting : [];
    private const string Waits = "waits:";

    // The sessions of the earlier launcher for the games that were taken over from it.
    internal IEnumerable<PlaySpan> Old(IEnumerable<OldSession> sessions)
    {
        var games = prior.Play.ToDictionary(row => row.PriorId, row => resolve(row.GameId), StringComparer.OrdinalIgnoreCase);
        foreach (var game in Waiting) games.TryAdd(game.Id, Waits + game.Id);
        return sessions.Where(one => games.ContainsKey(one.Game)).Select(one => new PlaySpan(games[one.Game], one.Start, one.Start + TimeSpan.FromSeconds(one.Seconds), TimeSpan.FromSeconds(one.Seconds)));
    }

    // Also of a game that is hidden or gone.
    internal string Title(string id) => library.Games.FirstOrDefault(game => game.Id == id)?.Shown ?? Games.Games.FirstOrDefault(game => game.Id == id)?.Title ?? (id.StartsWith(Waits, StringComparison.Ordinal) ? prior.Waiting.FirstOrDefault(game => Waits + game.Id == id)?.Title : null) ?? id;

    // What an earlier launcher counted for this game and all that were joined into it.
    internal PlayTime? Before(string id) => before.TryGetValue(id, out var time) ? time : null;

    // The game itself, every id that was joined into it, and those from a time without its library, for its history.
    internal IEnumerable<string> Parts(string id) => joined[id].Prepend(id).Concat(others[id]);

    // Whose covers count for this game, in this order.
    internal string[] Covers(string id) => facts.CoverOrder(Parts(id));
    internal int? IgdbNumber(string id) => Parts(id).Select(facts.IgdbNumber).FirstOrDefault(one => one != null);

    internal GameText? Text(string id) => facts.Shown(Parts(id));
    internal string? Trailer(string id) => facts.Trailer(Parts(id));

    internal int? Age(string id) => facts.Age(Parts(id));

    internal int? Year(string id) => Text(id)?.Released is { Length: >= 4 } date && int.TryParse(date[..4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int year) ? year : null;

    // Whether any source knows something about it: a text, a date, a number of Steam or a cover that was found.
    internal bool Knows(string id) => Text(id) is { } text && (text.Description ?? text.Genre ?? text.Released) != null || SteamNumber(id) != null || Parts(id).Any(part => facts.FoundCover(part) != null) || Length(id).Main != null;
    internal string? Clip(string id) => facts.Clip(Parts(id));
    internal string? Logo(string id) => facts.Logo(Parts(id));
    internal string? Art(string id) => facts.Art(Parts(id));
    internal uint? SteamNumber(string id) => facts.SteamNumber(Parts(id));
    internal (int? Main, int? Everything) Length(string id) => facts.Length(Parts(id));
    internal Integrations.Covers.PictureNames? Pictures(string id) => facts.Pictures(Today, Parts(id));
    internal void NoPictures(string id)
    {
        facts.NoPictures(Today, Parts(id));
        Save();
    }

    // The search and the import save too, but both are long over when the player presses a button.
    private void Save() => Task.Run(() =>
    {
        try { facts.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { GD.PushError($"game-facts.json: {error.Message}"); }
    });

    internal string? YouTube(string id) => facts.YouTube(Today, Parts(id));
    internal void RefuseYouTube(string id, string video)
    {
        facts.RefuseYouTube(Today, video, Parts(id));
        Save();
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    internal string? SteamTrailer(string id) => facts.SteamTrailer(Parts(id));

    // Games that are shown and have no other video. A game that is hidden or away right now keeps its trailer.
    internal (string Id, string Address)[] OnlySteamTrailers() => [.. LibraryGames.Shown(library).Where(game => Trailer(game.Id) == null)
        .Select(game => (game.Id, Address: SteamTrailer(game.Id))).Where(one => one.Address != null).Select(one => (one.Id, one.Address!))];
}

// The library file, the import and the player's corrections, all beside the screen.
// Every member is used only on the main thread.
internal sealed class GameLibrary : IDisposable
{
    private readonly string folder;
    private readonly bool search, lookUp;
    private readonly string? drive;
    internal bool OnTrialDrive => drive != null; // A test run converts by itself only there, never what lies on the real drives.
    private readonly Task<(LibraryFile File, LibraryBook Book, FactsFile Facts, SessionFiles Sessions, LibraryView View)> opening;
    private readonly Lock publishing = new();
    private readonly Lazy<EmulationData> emulation = new(EmulationData.Load);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FoundLaunch> checkedStarts = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> appIds = new(StringComparer.OrdinalIgnoreCase);
    private LibraryView? news;    // from a worker to the main thread
    private CancellationTokenSource? stop;
    private Task<ImportResult>? import;
    private Task edits = Task.CompletedTask;
    private volatile string? refused;
    private LibraryView? view;
    private SourceReport[] reports = [];
    private LibraryInfo? info;
    private bool done;
    private InternetLookup? internet;
    private volatile KeepJob? keep;
    private volatile NameWork? names;
    private NamesFile? namesFile;
    private AchievementTotals? totals;
    private OnlineAchievements? online;
    private readonly Lock webs = new();
    private readonly bool probe;
    private readonly string? progress;
    private System.Net.Http.HttpClient? web;
    private LumenJob? lumen;
    private readonly PlayniteCovers covers;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> copied = new();
    private CancellationTokenSource? copyStop;
    private Task<PlayniteCoverResult>? copying;
    private bool copyFailed; // Not again before the next start.
    private string[] looking = [];

    // The games whose cases are on the screen, the selected one first. Their covers are copied before all others.
    internal void LooksAt(string[] games) => Volatile.Write(ref looking, games);

    internal string? CoverProblem => covers.Problem;
    internal (int Done, int Total)? Copied => covers.Open || copying != null ? covers.Progress : null;

    // Opening takes about 0.1 s, so it starts first and runs while the 3D scene is made.
    // Without search only games.json is read: test profiles must not fill up with the games of this PC.
    // Drive is only for tests: a folder that stands for the drives of this PC.
    // Probe: a test run, in which nobody is asked about achievements. Progress is a folder of made-up progress files for one. They count
    // instead of those of the player.
    internal GameLibrary(string folder, bool search, bool lookUp, bool probe = false, string? progress = null, string? drive = null, Launchers hidden = Launchers.None, OwnFolders? own = null, OwnFolders? left = null)
    {
        this.hidden = hidden;
        (this.own, this.left) = (own ?? OwnFolders.None, left ?? OwnFolders.None);
        (this.probe, this.progress, this.drive) = (probe, progress, drive);
        this.lookUp = lookUp;
        this.folder = folder;
        this.search = search;
        covers = new(folder);
        Profiles = new(folder);
        unconverted = new(folder);
        found = new(folder, (id, stop) => Update(id, true, stop));
        // The first picture shows the games played last, so their log is read beside the library.
        var log = Task.Run(() =>
        {
            var sessions = new SessionFiles(folder) { Profile = Profiles.Active.Id };
            _ = sessions.History;
            return sessions;
        });
        ageLimit = Profiles.Active.Limited;
        opening = Task.Run(() =>
        {
            var file = new LibraryFile(folder, TimeProvider.System);
            var library = file.Load();
            var facts = new FactsFile(folder, later: true);
            if (ageLimit) facts.Load(); // Without the ages the first picture would be empty, and the place in the list lost.
            var prior = Prior(file);
            var sessions = log.GetAwaiter().GetResult();
            return (file, new LibraryBook(file, library), facts, sessions, new LibraryView(library, facts, prior, Profiles.Active, this.hidden, [], sessions.History)); // The list of the updates comes with the next view: nothing more is read before the first picture.
        });
    }

    private volatile Launchers hidden;
    private volatile OwnFolders own;

    // Asked in every picture. Other folders are searched at once.
    internal void Use(OwnFolders folders, OwnFolders taken)
    {
        left = taken;
        if (own.Equals(folders)) return;
        string[] gone = [.. own.All.Except(folders.All, StringComparer.OrdinalIgnoreCase)], still = folders.All;
        own = folders;
        if (gone.Length > 0) Edit(library => LibraryEdits.Leave(library, gone, still));
        Search();
    }
    internal bool Searches => search && OperatingSystem.IsWindows();

    // What lies in a folder, for the page that chooses one. Null: the drives.
    internal Task<FolderLook> Look(string? folder) => Task.Run(() => FolderLooks.At(folder, drive != null ? [drive] : [.. DriveInfo.GetDrives().Where(one => one.DriveType is DriveType.Fixed or DriveType.Removable && one.IsReady).Select(one => one.RootDirectory.FullName)], emulation.Value));

    // Asked in every picture. The lists are made anew when the player has hidden a launcher or shows it again.
    internal void Hide(Launchers launchers)
    {
        if (hidden == launchers) return;
        hidden = launchers;
        Refresh();
    }

    internal Profiles Profiles { get; }
    private readonly bool ageLimit; // It began in a profile with an age limit, so the texts were read before the first picture.

    // Another one plays now. Their games and hours come with the next view. False: it could not be saved, and nothing has changed.
    internal bool ChooseProfile(string id)
    {
        if (!Profiles.Choose(id)) return false;
        Sessions.Profile = id;
        // At once, so nobody can start a game of the other one.
        if (Whole) Publish(opening.Result.Book);
        else Refresh();
        return true;
    }

    // What the first picture does not need. It begins about a third of a second later: the second picture takes 70 ms anyway, and a
    // press that is shorter than a picture gets lost in it. Everything that uses the facts waits for it.
    private const int QuietPolls = 20;
    private int polls;
    private Task? rest;
    private bool Whole => rest is { IsCompleted: true };

    private void ReadRest()
    {
        if (rest != null || !opening.IsCompletedSuccessfully || ++polls < QuietPolls) return;
        bool loaded = ageLimit;
        rest = Task.Run(() =>
        {
            if (!loaded) opening.Result.Facts.Load();
            keep = new(folder, new(folder));
            names = new(namesFile = new(folder));
            Integrations.Trailers.SteamTrailer.Clean(folder);
            WebScreen.Clean(folder);
            // Before the first import home shows games.json itself. An empty library would take it away again.
            if (opening.Result.Book.Now.Games.Length > 0) Publish(opening.Result.Book);
        });
        rest.ContinueWith(failed => GD.PushError($"The texts could not be read: {failed.Exception}"), TaskContinuationOptions.OnlyOnFaulted);
    }

    // Waits for the file if it is not open yet.
    internal LibraryView View => view ??= opening.GetAwaiter().GetResult().View;
    // From here on only the main thread uses them.
    internal SessionFiles Sessions => opening.GetAwaiter().GetResult().Sessions;
    internal string? Message => opening.IsCompletedSuccessfully ? opening.Result.Book.Unsaved ?? refused ?? opening.Result.File.Message : null;
    // Only why something is not saved. Message also has news of another kind.
    internal string? Unsaved => !opening.IsCompletedSuccessfully ? null : opening.Result.Book.Unsaved ?? refused ?? (opening.Result.File.Saves ? null : opening.Result.File.Message);
    internal bool Searching => !done;

    // For the settings. The same object until something changes.
    internal LibraryInfo Info
    {
        get
        {
            if (info?.Searching != Searching) info = null;
            return info ??= new LibraryInfo([.. reports.Where(r => r.Source != LibrarySources.File || r.Games > 0 || r.Problem != null)
                .Select(r => (Name(r.Source), r.Problem != null ? "Problem" : r.Games == 1 ? "1 game" : $"{r.Games.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} games"))], View.Hidden, Searching)
                { Problems = [.. reports.Where(r => r.Problem != null).Select(r => (Name(r.Source), r.Problem!))] };
        }
    }

    // Null while the library is not open yet, and in test profiles without their own folder for Playnite.
    internal LumenJob? Lumen(string? appData) => lumen ??= Whole && (search || appData != null)
        ? new(folder, appData, opening.Result.File, opening.Result.Book, covers, opening.Result.Facts) : null;

    // Whether Playnite has a library here. Asked once, after the first search. Null: not known yet.
    private Task<bool>? playnite;
    internal bool? HasPlaynite(string? appData)
    {
        if (!search && appData == null) return false;
        if (playnite == null && done) playnite = Task.Run(() => LumenJob.Exists(appData));
        return playnite is { IsCompleted: true } known ? known.IsCompletedSuccessfully && known.Result : null;
    }

    internal bool Saves => opening.IsCompletedSuccessfully && opening.Result.File.Saves;

    // After something else than an import has changed the library.
    internal void Refresh() => Task.Run(() => Publish(opening.Result.Book));

    private static string Name(string source) => source switch
    {
        LibrarySources.Local => "Local folders",
        LibrarySources.Emulated => "Emulated games",
        LibrarySources.Recomp => "Recompiled games",
        LibrarySources.File => "games.json",
        _ => Launcher.Name(source) ?? source
    };

    internal void Search() => (done, again) = (false, true);
    private volatile OwnFolders left = OwnFolders.None; // Taken off the list. A search that was on its way can have found their games once more.
    private bool again; // Asked for since the last whole search began. That one may have read the folders already.

    // No correction is on its way.
    internal bool Settled => edits.IsCompleted;

    // Every correction of the player is on the screen, so what stands there is what starts. A running search can still know more.
    internal bool UpToDate => Settled && Volatile.Read(ref news) == null;

    // Corrections are saved in their order, after a running save of the import. The next picture does not wait for it.
    internal void Edit(Func<LibrarySnapshot, LibraryChange> edit)
    {
        var book = opening.GetAwaiter().GetResult().Book;
        edits = edits.ContinueWith(_ =>
        {
            var (changed, problem) = book.Change(edit, out bool refused);
            // It does not hold, and the player has to know. Said until the next correction.
            this.refused = refused ? "That could not be saved." : null;
            if (problem != null) GD.PushError($"Library: {problem}");
            if (changed) Publish(book);
        }, TaskScheduler.Default);
    }

    // One at a time and always from the newest library, so an older view never replaces a newer one.
    private void Publish(LibraryBook book)
    {
        lock (publishing) Volatile.Write(ref news, new LibraryView(book.Now, opening.Result.Facts, Prior(opening.Result.File), Profiles.Active, hidden, found.Found.Keys));
    }

    // Hours that cannot be read are missing on the screen. They never keep the library from opening.
    private static PriorRows Prior(LibraryFile file)
    {
        try { return file.LoadPrior(); }
        catch (IOException error)
        {
            GD.PushError(error.Message);
            return PriorRows.Empty;
        }
    }

    // Null until the first picture has been there for a moment.
    internal KeepJob? Keep => Whole ? keep : null;

    // The games whose name Sofaro does not find for sure.
    internal NameWork? Names => Whole && !Profiles.Active.Limited ? names : null;

    // Test profiles never use the internet. Null: there is no list to look in.
    internal Task<NameHit[]?> Typed(string console, string text, bool online, CancellationToken stop) => internet?.Typed(console, text, online, stop) ?? Task.FromResult<NameHit[]?>(null);
    internal bool LookingUp => lookUp && internet?.Rests(View.Library) != true;
    internal string? KeptTrailer(string id) => Keep?.Find(View.Parts(id));

    // A game of a launcher stands in the library, now or once, or the player gave a key for Steam.
    internal bool HasLauncher
    {
        get
        {
            var library = View.Library;
            if (launchers is not { } known || !ReferenceEquals(known.Library, library)) launchers = (library, library.Installations.Any(place => StoreLinks.Install(place.Source, place.SourceKey) != null));
            return launchers!.Value.Any;
        }
    }
    private (LibrarySnapshot Library, bool Any)? launchers;

    // Everything the player owns at Steam, with their key. Nobody is asked without the yes to the internet.
    internal Task<(bool Key, InstallOffer[] Owned)> Owned(bool online, CancellationToken stop) => Task.Run(async () =>
    {
        if (!online || !lookUp) return (false, Array.Empty<InstallOffer>());
        var games = LazyInitializer.EnsureInitialized(ref owned, () => new(Web, TimeProvider.System, Secrets, folder));
        return games.HasKey ? (true, await games.Get(stop).ConfigureAwait(false)) : (false, []);
    }, stop);
    private OwnedGames? owned;

    // Test profiles never use the internet.
    internal bool MayLookUp => lookUp;

    // The keys of the player, and in a test run made-up ones.
    internal ISecretStore Secrets => secrets ??= probe || !OperatingSystem.IsWindows() ? new TrialKeys() : new CredentialStore();
    private ISecretStore? secrets;
    internal Task<KeyState> CheckKey(KeyService service) => KeyCheck.Ask(service, lookUp ? Web : new(new NoInternet()), TimeProvider.System, Secrets, folder, closing.Token);
    private readonly CancellationTokenSource closing = new();
    internal void KeysChanged() => internet?.Again();

    // The large picture and the logo of a game: the files of Playnite first, then those of Steam, then with a key of the player those of
    // SteamGridDB. They are loaded when somebody looks at the game. Online: the player allows the internet. Asked in every picture, and nothing here waits.
    internal string? Art(string id, bool online) => View.Art(id) ?? OfSteam(id, online).Art ?? (SteamDone(id) ? Grid.Art(id, Question(id), online && lookUp) : null);
    internal string? Logo(string id, bool online) => View.Logo(id) ?? OfSteam(id, online).Logo ?? (SteamDone(id) ? Grid.Logo(id, Question(id), online && lookUp) : null);
    private bool SteamDone(string id) => View.SteamNumber(id) is not { } app || steamArt?.Settled(app) == true;
    private GridQuestion Question(string id)
    {
        if (question.View != View || question.Id != id) question = (View, id, new(View.Title(id), View.SteamNumber(id)));
        return question.Of;
    }
    private (LibraryView? View, string Id, GridQuestion Of) question = (null, "", new("", null)); // The title is searched among all games, and this is asked in every picture.
    private GridArt Grid => grid ??= new(Web, TimeProvider.System, folder, Secrets);
    private GridArt? grid;

    // A cover for the game somebody looks at, when it has none and the other places were asked already. The id of the game whose cover has to be read again.
    internal string? FindCover(string id, bool online)
    {
        if (!lookUp || LookingUp || !Whole) return null;
        var parts = View.Covers(id);
        return (moreCovers ??= new(Web, TimeProvider.System, folder, Secrets)).Look(id, Wanted(id), online, () => parts.Any(new Integrations.Covers.CoverPlace(folder).Has));
    }
    private MoreCovers? moreCovers;
    private CoverWanted Wanted(string id)
    {
        if (cover.View != View || cover.Id != id) cover = (View, id, new(View.Title(id), View.SteamNumber(id), View.IgdbNumber(id)));
        return cover.Of;
    }
    private (LibraryView? View, string Id, CoverWanted Of) cover = (null, "", new("", null, null)); // Asked in every picture.
    private (string? Art, string? Logo) OfSteam(string id, bool online) =>
        View.SteamNumber(id) is { } app ? (steamArt ??= new(Integrations.Trailers.SteamTrailer.CreateClient(), TimeProvider.System, folder)).Of(app, online && lookUp) : default;
    private SteamArt? steamArt;

    // What the player can read about this game. Only files that lie with it, and only Windows can draw them.
    internal Task<string[]> Manuals(string id)
    {
        var library = View.Library;
        string[] ids = [.. View.Parts(id)];
        return Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows()) return [];
            var language = System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName;
            var resolve = library.Resolver();
            return library.Installations.Where(one => resolve(one.GameId) == id && !one.Hidden && one.State is not (InstallState.Missing or InstallState.Offline))
                .SelectMany(one => one.Source == LibrarySources.Emulated ? ManualFiles.OfRom(one.SourceKey, language) : ManualFiles.OfFolder(one.Folder, language)).Concat(ManualSource.Loaded(ids)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        });
    }

    // From the internet, only when the player asks for it.
    private ManualSearch ManualSource => LazyInitializer.EnsureInitialized(ref manualSource, () => new(ManualSearch.CreateClient(), TimeProvider.System, folder));
    private ManualSearch? manualSource;

    internal Task<(ManualOffer[] Offers, string? Problem)> FindManual(string id, CancellationToken stop)
    {
        if (!lookUp) return Task.FromResult<(ManualOffer[], string?)>(([], null));
        var (library, title, steam) = (View.Library, View.Title(id), View.SteamNumber(id));
        return Task.Run(() =>
        {
            var resolve = library.Resolver();
            var at = library.Installations.Where(one => resolve(one.GameId) == id).OrderBy(one => one.State).FirstOrDefault();
            // A port is a program of its own, and the manual is that of the game it was made from.
            var console = at == null ? null : at.Source == LibrarySources.Recomp ? null : at.Console ?? PriorGame.Pc;
            return ManualSource.Find(title, console, console is null or PriorGame.Pc ? steam : null, System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName, stop);
        }, stop);
    }

    internal Task<(string? File, string? Problem)> LoadManual(string id, ManualOffer offer, Action<double> progress, CancellationToken stop) => Task.Run(() => ManualSource.Load(id, offer, progress, stop), stop);

    // Whether the files of an old game can be stored smaller. Both are null when there is nothing to say.
    internal Task<(CompressPlan? Plan, SmallerOffer? Offer)> Smaller(string id)
    {
        var library = View.Library;
        return Task.Run<(CompressPlan?, SmallerOffer?)>(() =>
        {
            if (!OperatingSystem.IsWindows() || LibraryGames.Emulated(library, id) is not { State: InstallState.Ready } at) return default;
            var (plan, problem) = CompressRules.Of(emulation.Value, at.Console, at.SourceKey);
            if (problem != null) return (null, new("", 0, "", problem));
            if (plan == null) return default;
            // It has to be told that the game lies in another file now, or the game would lose its hours and its cover.
            problem = !Saves ? Say.It("Changes are not saved right now, so Sofaro leaves the files as they are.") : Tools().For(plan.Kind) == null ? Say.It($"{CompressTools.Name(plan.Kind)} would do it, and it is not on this PC. Sofaro looks in the folder \"Tools\" beside your emulators.") : null;
            return (problem == null ? plan : null, new(plan.Format, plan.Size, plan.Folder, problem));
        });
    }

    // Whether this game lies in an archive that its emulator cannot open. Both are null when there is nothing to say.
    internal Task<(UnpackPlan? Plan, UnpackOffer? Offer)> Packed(string id)
    {
        var library = View.Library;
        return Task.Run<(UnpackPlan?, UnpackOffer?)>(() =>
        {
            if (!OperatingSystem.IsWindows() || LibraryGames.Emulated(library, id) is not { State: InstallState.Ready } at || !emulation.Value.IsArchive(at.SourceKey)) return default;
            var installed = Emulators(Drives()).All;
            var olds = string.Join(", ", UnpackedGames.Olds(at.SourceKey));
            if (!GameUnpacker.Waits(emulation.Value, installed, at.Console, at.SourceKey)) return olds == "" ? default : (null, new("", 0, "", Olds: olds, Waits: false));
            var (plan, problem) = new GameUnpacker().Look(at.SourceKey, at.Console!, default, emulation.Value);
            var emulator = emulation.Value.System(at.Console)!.Start.Select(start => start.Emulator).First(name => installed.Any(one => one.Info.Name == name));
            return plan == null && problem == null ? default : (plan, new(emulator, plan?.Bytes ?? 0, UnpackedGames.PlaceOf(at.SourceKey), problem, olds));
        });
    }

    // Takes minutes. Nothing of the library changes: the game goes on being its archive.
    internal Task<UnpackResult> Unpack(UnpackPlan plan, Action<double> progress, CancellationToken stop) => Task.Factory.StartNew(() =>
    {
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        return new GameUnpacker().Unpack(emulation.Value, plan, () => stop.IsCancellationRequested ? Say.It("It was stopped. Nothing was changed.") : null, progress, stop);
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private CompressTools Tools()
    {
        var drives = Drives();
        return CompressTools.Find(EmulationFolders.Emulators(emulation.Value, drives).Folders, Emulators(drives).All);
    }

    // Takes minutes. Playing: a game was started meanwhile.
    internal Task<CompressResult> MakeSmaller(string id, CompressPlan plan, Func<bool> playing, Action<CompressStage, double> progress, CancellationToken stop)
    {
        var book = opening.GetAwaiter().GetResult().Book;
        return Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            string[] programs = [.. emulation.Value.System(plan.Console)!.Start.Select(start => start.Emulator).Distinct().SelectMany(name => emulation.Value.Emulators.Where(one => one.Name == name).SelectMany(one => one.Programs))];
            string? Busy() => playing() ? Say.It("A game was started, so it was stopped. Nothing was changed.") : programs.Any(IsRunning) ? Say.It("Its emulator is running. Close it first.") : null;
            bool held = false;
            try
            {
                var compressor = new GameCompressor(CompressNotes, Tools());
                var result = compressor.Run(plan, Busy, (stage, part) =>
                {
                    progress(stage, part);
                    if (stage == CompressStage.Swapping && !held) Monitor.Enter(filing, ref held);
                }, stop);
                if (result.Note is { } note && Refile(book, compressor, note)) Publish(book);
                checkedStarts.TryRemove(id, out _); // It names the old file.
                if (result is { Problem: not null, Later: false }) unconverted.Add(plan);
                // Gone by now, unless one of them was held.
                return result.Note is { } last && !GameCompressor.Leaves(plan, last.Originals) ? result with { Note = last with { Originals = "" } } : result;
            }
            finally { if (held) Monitor.Exit(filing); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    // The next game that has a better format, for the player who wants all of them converted. Not one that was tried and did not get smaller, and not one that is
    // still being copied. Null: there is none. Reads folders, so it runs beside the screen.
    internal Task<(string Id, CompressPlan Plan)?> NextToConvert(CancellationToken stop)
    {
        var library = View.Library;
        return Task.Run<(string, CompressPlan)?>(() =>
        {
            if (!OperatingSystem.IsWindows() || !Saves) return null;
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            try
            {
                var tools = Tools();
                var resolve = library.Resolver();
                foreach (var at in library.Installations.Where(one => one is { Source: LibrarySources.Emulated, State: InstallState.Ready } && (drive == null || Path.GetFullPath(one.SourceKey).StartsWith(Path.GetFullPath(drive) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
                {
                    stop.ThrowIfCancellationRequested();
                    if (!CompressRules.Perhaps(emulation.Value, at.Console, at.SourceKey) || CompressRules.Of(emulation.Value, at.Console, at.SourceKey).Plan is not { } plan
                        || tools.For(plan.Kind) == null || unconverted.Has(plan) || !plan.Rests(DateTime.UtcNow)) continue;
                    return (resolve(at.GameId), plan);
                }
                return null;
            }
            finally { Thread.CurrentThread.Priority = ThreadPriority.Normal; } // It goes back to the others.
        }, stop);
    }

    private readonly Unconverted unconverted;

    private static bool IsRunning(string program)
    {
        var found = System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(program));
        foreach (var one in found) one.Dispose();
        return found.Length > 0;
    }

    private string CompressNotes => Path.Combine(folder, "compressing");
    private readonly object filing = new();
    private bool refiled; // Guarded by filing.

    // Once, before the first search: a game whose files were exchanged when the PC or Sofaro stopped.
    private void Refile(LibraryBook book)
    {
        // Another Sofaro has the library, or it cannot be read: the notes wait, and the work of the other one is not touched.
        if (refiled || !Saves) return;
        refiled = true;
        if (!Directory.Exists(CompressNotes)) return;
        var compressor = new GameCompressor(CompressNotes, new());
        foreach (var note in compressor.Recover()) Refile(book, compressor, note);
    }

    // The note is kept until the library has really saved it.
    private bool Refile(LibraryBook book, GameCompressor compressor, CompressNote note)
    {
        var (changed, problem) = book.Change(library => LibraryMerge.Refiled(library, note.OldKey, note.NewKey, note.Size), out bool refused);
        if (problem != null) GD.PushError($"Library: {problem}");
        if (problem == null && !refused && Saves) compressor.Told(note.Id);
        return changed;
    }

    internal static Task<string[]> Programs(string folder) => Task.Run(() => LocalGames.Programs(folder, default));

    // Once per frame. Free means that no game runs or starts. Online is the setting of the player, cover gets the games
    // that have a new one. True when View is a new one.
    internal bool Poll(bool free, bool online, bool keepTrailers, Action<string> cover)
    {
        ReadRest();
        if (import == null)
        {
            if (free && Whole && !done)
            {
                watch?.TakeAll();
                Start(opening.Result.File, opening.Result.Book);
            }
            else if (watching && Whole && done && watch!.Take() is { Length: > 0 } due) Start(opening.Result.File, opening.Result.Book, WatchedPlaces.Together(due));
        }
        else if (!import.IsCompleted)
        {
            // Never beside a game. What was read so far is kept, the rest follows after it.
            if (!free) stop!.Cancel();
        }
        else Finish(import);
        // Without a library that is saved the ids are gone after closing.
        bool busy = Whole && opening.Result.File.Saves && Copying(free && import == null, cover);
        if (Whole && opening.Result.File.Saves && free && done && import == null && !busy) Keep?.Sweep(View);
        // After the import, so nothing competes with it. Test profiles never use the internet.
        // Without a library that is saved the ids are gone after closing, and covers under them would be loaded for nothing.
        if (lookUp && Whole && opening.Result.File.Saves)
        {
            internet ??= new(folder, opening.Result.Facts, namesFile!, (at, library) => AppId(null, at, library));
            if (internet.Poll(free && online && done && import == null && !busy, View.Library, cover)) Task.Run(() => Publish(opening.Result.Book));
            if (found.Poll(free && online && done && import == null && !busy && internet.Rests(View.Library), Updatable, View.Title)) Task.Run(() => Publish(opening.Result.Book));
            Keep?.Poll(keepTrailers && free && online && done && import == null && !busy && internet.Rests(View.Library), View);
        }

        if (Interlocked.Exchange(ref news, null) is not { } next) return false;
        view = next;
        info = null;
        return true;
    }

    // The covers of Playnite, one after the other and never beside a game. True while there is something to do.
    private bool Copying(bool start, Action<string> cover)
    {
        while (copied.TryDequeue(out var id)) cover(id);
        if (copying == null)
        {
            if (!covers.Open || copyFailed) return false;
            if (!start) return true;
            copyStop = new();
            var token = copyStop.Token;
            var resolve = View.Library.Resolver();
            var facts = opening.Result.Facts;
            copying = Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                return covers.Run(resolve, copied.Enqueue, token, facts, () => Volatile.Read(ref looking));
            }, default, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return true;
        }
        if (!start) copyStop!.Cancel();
        // The last ones can still be on their way to the queue.
        if (!copying.IsCompleted || !copied.IsEmpty) return true;
        if (copying.IsFaulted) GD.PushError($"Covers of Playnite: {copying.Exception!.InnerException}");
        else GD.Print($"Covers of Playnite: {copying.Result.Taken} taken, {copying.Result.Unusable} unusable{(copying.Result.Stopped ? ", goes on later" : "")}{(copying.Result.Problem is { } problem ? $". {problem} {copying.Result.Detail}" : "")}");
        copyFailed = copying.IsFaulted || copying.Result.Problem != null;
        copyStop!.Dispose();
        copying = null;
        return covers.Open && !copyFailed;
    }

    private void Start(LibraryFile file, LibraryBook book, string[]? only = null)
    {
        (searching, began) = (only, Ticks);
        if (only == null) again = false;
        stop = new();
        var token = stop.Token;
        var completion = new TaskCompletionSource<ImportResult>();
        // Below normal, so the picture and the controller always come first.
        new Thread(() =>
        {
            try
            {
                ImportResult result;
                // Not while the files of a game are being exchanged: a search in the middle would take the new ones for another game.
                lock (filing)
                {
                    Refile(book);
                    if (only == null && left.All is { Length: > 0 } gone) book.Change(library => LibraryEdits.Leave(library, gone, own.All, LibrarySources.Recomp), out _);
                    result = new LibraryImport(book, TimeProvider.System, () => Guid.NewGuid().ToString("N"), earlier).Run(Sources(book, only), token);
                }
                if (result.Changed)
                {
                    Arrived(file, book);
                    Publish(book);
                }
                if (!token.IsCancellationRequested) file.CopyIfDue();
                completion.SetResult(result);
            }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Game import" }.Start();
        import = completion.Task;
    }

    // Hours from before Sofaro that wait for a game that has just come.
    private void Arrived(LibraryFile file, LibraryBook book)
    {
        try
        {
            var played = new Lazy<HashSet<string>>(() => [.. new SessionFiles(folder).Spans().Select(session => session.Game)]);
            if (PriorArrivals.Join(new PriorStore(book, file), id => played.Value.Contains(id))) GD.Print("Hours from before Sofaro have joined their games.");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException) { GD.PushError($"Hours that wait: {error.Message}"); } // The next search tries again.
    }

    private void Finish(Task<ImportResult> finished)
    {
        bool ended = !stop!.IsCancellationRequested || finished.IsFaulted;
        var some = searching;
        // Cut off by a game: these sources still have their news.
        if (some == null) done = ended && !again;
        else if (!ended) watch?.Cut(some);
        stop.Dispose();
        stop = null;
        import = null;
        info = null;
        if (finished.IsFaulted)
        {
            GD.PushError($"Import failed: {finished.Exception}");
            // Nobody knows what went wrong, so the sources try again, more and more rarely.
            watch?.Ended([.. (some ?? EverySource).Select(source => (source, false, true))], Ticks - began, false);
            return;
        }
        if (some != null && ended) reports = [.. reports.Select(old => finished.Result.Reports.FirstOrDefault(report => report.Source == old.Source) ?? old)];
        else if (some == null && ended) reports = finished.Result.Reports;
        if (ended) watch?.Ended([.. finished.Result.Reports.Select(report => (report.Source, report.Unfinished, report.Problem != null))], Ticks - began, finished.Result.Changed);
        foreach (var report in finished.Result.Reports) GD.Print($"Import: {report}");
    }

    // What a port needs from the original game, when that is known. The key of a port is its repository.
    internal RomNeed? Needs(string game)
    {
        var library = View.Library;
        var resolve = library.Resolver();
        return library.Installations.Where(i => i.Source == LibrarySources.Recomp && i.State != InstallState.Missing && resolve(i.GameId) == game)
            .Select(i => RecompRoms.For(i.SourceKey)).FirstOrDefault(need => need != null);
    }

    // Among the player's own games for that console. On a worker, some of them are large.
    internal Task<(RomAnswer, int, int)> LookForRom(RomNeed need, CancellationToken stop)
    {
        var places = View.Library.Installations.Where(i => i.Source == LibrarySources.Emulated && i.Console == need.Console).ToArray();
        string[] files = [.. places.Where(i => i.State == InstallState.Ready).Select(i => i.SourceKey)];
        return Task.Run(() => (RecompRoms.Check(need, files, stop), files.Length, places.Count(i => i.State == InstallState.Offline)), stop);
    }

    // Whether a game of a console is there. The table is the same object until something in it changes.
    // PC games that stand there twice, looked for beside the screen for every state of the library. Until it is known, what was known before.
    private (LibrarySnapshot Library, Task<TwinPair[]> Found)? twins;
    // Worked out anew when the library changes or the search on the internet is over, on a worker. Null: not known yet.
    internal GameQuestion[]? Questions
    {
        get
        {
            var now = View;
            bool whole = done && !LookingUp;
            if (questions is not { } last || (!ReferenceEquals(last.View, now) || last.Whole != whole) && last.Found.IsCompleted)
                questions = last = (now, whole, Task.Run(() => LibraryQuestions.Find(now.Library, whole && lookUp ? now.Knows : null)));
            if (last.Found.IsCompletedSuccessfully) knownQuestions = last.Found.Result;
            return knownQuestions;
        }
    }
    private (LibraryView View, bool Whole, Task<GameQuestion[]> Found)? questions;
    private GameQuestion[]? knownQuestions;

    // The same name on several consoles.
    internal TwinPair[]? AcrossConsoles
    {
        get
        {
            var now = View;
            if (across is not { } last || !ReferenceEquals(last.View, now) && last.Found.IsCompleted) across = last = (now, Task.Run(() => Sofaro.Core.Twins.Across(now.Library, now.Year)));
            if (last.Found.IsCompletedSuccessfully) knownAcross = last.Found.Result;
            return knownAcross;
        }
    }
    private (LibraryView View, Task<TwinPair[]> Found)? across;
    private TwinPair[]? knownAcross;

    private TwinPair[]? knownTwins;
    internal TwinPair[]? Twins
    {
        get
        {
            var library = View.Library;
            if (twins is not { } last || !ReferenceEquals(last.Library, library) && last.Found.IsCompleted) twins = last = (library, Task.Run(() => Sofaro.Core.Twins.Find(library)));
            if (last.Found.IsCompletedSuccessfully) knownTwins = last.Found.Result;
            return knownTwins;
        }
    }

    private (GameTable Table, bool Any)? emulated;
    internal bool HasEmulated
    {
        get
        {
            var table = View.Games;
            if (emulated is not { } known || !ReferenceEquals(known.Table, table)) emulated = (table, table.Consoles.Any(console => console is not (Consoles.Pc or PriorGame.Recompilation)));
            return emulated!.Value.Any;
        }
    }

    // For the page "Emulators". Looked for again each time, beside the screen, because a drive can sleep.
    // Speaks: the language the player wants for the consoles, by the name of a culture. Empty: as Windows.
    internal Task<(ConsoleCheck[], EmulatorCheck[])> CheckEmulators(string speaks, SetupPad pad)
    {
        var table = View.Games;
        return Task.Run(() =>
        {
            Loader.Clean();
            Setup.Speak(speaks == "" ? null : System.Globalization.CultureInfo.GetCultureInfo(speaks), pad);
            var installed = Emulators(Drives()).All;
            var games = table.Games.CountBy(Consoles.Of).ToDictionary();
            return (EmulationCheck.Of(emulation.Value, installed, table.Consoles.Select(console => (console, games.GetValueOrDefault(console)))), EmulationCheck.Emulators(emulation.Value, installed, Setup, new(Setup, UserFolders.Current()), Tv));
        });
    }

    private static SetupResult OpenFolder(string? place)
    {
        if (place == null) return new(Say.It("The folder is not there any more."));
        using var opened = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(place) { UseShellExecute = true });
        return new();
    }

    // What really lies on the buttons of the running game, for the page over it. Only RetroArch has such shortcuts. Reads two files, so beside the screen.
    internal Task<PadShortcuts?> PadKeys(string id) => Task.Run(() =>
        LibraryGames.Emulated(View.Library, id) is not null && checkedStarts.TryGetValue(id, out var launch) && Emulators(Drives()).All.FirstOrDefault(one => string.Equals(one.Program, launch.Program, StringComparison.OrdinalIgnoreCase)) is { } emulator
            ? Setup.Shortcuts(emulator) : null);

    // One for all, because it remembers what the page has shown.
    // On a worker: a drive can sleep.
    internal Task<bool> RetroArchOpensToo(string program) => Task.Run(() => Emulators(Drives()).All.FirstOrDefault(one => string.Equals(one.Program, program, StringComparison.OrdinalIgnoreCase)) is { } emulator && Setup.MenuOpensToo(emulator));

    private EmulatorSetup Setup => LazyInitializer.EnsureInitialized(ref emulatorSetup, () => new(Path.Combine(folder, "emulators"), UserFolders.Current()));
    private EmulatorSetup? emulatorSetup;
    private RetroArchLook Tv => new(Path.Combine(folder, "emulators"), Setup);
    private GameLooks Looks => new(Tv, UserFolders.Current());

    // The screen Sofaro stands on, in pixels. Set on the main thread and read on workers, so it is one object.
    internal sealed record Pixels(int Width, int Height);
    private volatile Pixels? screen;
    internal void StandsOn(int width, int height) { if (screen is not { } now || now.Width != width || now.Height != height) screen = new(width, height); }

    // As it will be while this game runs: a game can have a resolution of its own, "1920x1080@60".
    private (int, int)? ScreenOf(LibrarySnapshot library, string id)
    {
        var parts = OptionOf(library, id, PcForGame.Screen)?.Split('x', '@');
        if (parts is [var wide, var high, ..] && int.TryParse(wide, System.Globalization.CultureInfo.InvariantCulture, out int width) && int.TryParse(high, System.Globalization.CultureInfo.InvariantCulture, out int height)) return (width, height);
        return screen is { } now ? (now.Width, now.Height) : null;
    }

    private static string? OptionOf(LibrarySnapshot library, string id, string name) => library.Resolver()(id) is var game ? library.Options.FirstOrDefault(option => option.GameId == game && option.Name == name)?.Value : null;

    // The folder of a console in which this game lies although it is for another one. Null: it lies where it belongs, or in a folder of no console.
    internal string? OtherFolder(string id) => LibraryGames.Emulated(View.Library, id) is { Console: { } console } at ? emulation.Value.OtherFolder(at.SourceKey, console) : null;

    // What the options of a game can offer about the look of an old screen. Null: nothing, or it is not emulated.
    internal Task<GameLook?> LookOf(string id) => Task.Run(() =>
    {
        var seen = Seen(id);
        if (LibraryGames.Emulated(seen, id) is not { } installation) return null;
        var installed = Emulators(Drives()).All;
        return EmulatedStart.Now(emulation.Value, installed, installation.Console, installation.SourceKey).Launch is { } launch
            ? Looks.Offers(launch, installed, emulation.Value.System(installation.Console)?.Name ?? "", ScreenOf(seen, id)) : null;
    });

    // Only after the player has said yes. The emulator is looked for again, because its folder can have moved.
    internal Task<SetupResult> SetUpEmulator(EmulatorWork work, string name) => Task.Run(() =>
    {
        if (Emulators(Drives()).All.FirstOrDefault(one => one.Info.Name == name) is not { } emulator) return new SetupResult(Say.It($"{name} is not there any more."));
        var setup = Setup;
        return work switch
        {
            EmulatorWork.Undo => setup.Undo(emulator),
            EmulatorWork.ClearCache => new EmulatorTools(setup, UserFolders.Current()).Clear(emulator, (path, bytes) => OperatingSystem.IsWindows() && RecycleBin.Take(path, bytes)),
            EmulatorWork.TvLook => Tv.Next(emulator),
            EmulatorWork.TvFrame => Tv.NextFrame(emulator),
            EmulatorWork.OpenPatches => OpenFolder(new EmulatorTools(setup, UserFolders.Current()).PatchFolder(emulator)),
            _ => setup.ApplySeen(emulator, work == EmulatorWork.Fill) ?? new(Say.It("Look again first."))
        };
    });

    // Emulators that Sofaro has loaded itself lie in a folder of their own. Asked for only by the player.
    internal string EmulatorsPlace => Path.Combine(folder, "programs");
    private EmulatorDownload Loader => LazyInitializer.EnsureInitialized(ref loader, () => new(EmulatorDownload.CreateClient(), EmulatorsPlace));
    private EmulatorDownload? loader;
    private readonly CancellationTokenSource loads = new(); // Ends with Sofaro.
    private Task lastLoad = Task.CompletedTask;
    private Task<T> Loads<T>(Func<CancellationToken, Task<T>> work, CancellationToken stop)
    {
        var both = CancellationTokenSource.CreateLinkedTokenSource(stop, loads.Token);
        var run = Task.Run(() => work(both.Token), both.Token);
        lastLoad = run.ContinueWith(_ => both.Dispose(), TaskScheduler.Default);
        return run;
    }
    internal Task<EmulatorOffer> AskForEmulator(string name, CancellationToken stop) => Loads(end => Loader.Ask(name, end), stop);
    internal Task<SetupResult> GetEmulator(EmulatorOffer offer, Action<double> progress, CancellationToken stop) =>
        Loads(end => Loader.Get(offer, emulation.Value.Emulators.First(one => one.Name == offer.Emulator).Programs, progress, end), stop);
    internal Task<EmulatorOffer> AskForCore(string core, CancellationToken stop) => Loads(end => Loader.AskCore(core, Emulators(Drives()).All.FirstOrDefault(one => one.Info.Name == "RetroArch") is { } retro ? InstalledEmulators.Licence(retro, core) : null, end), stop);
    internal Task<SetupResult> GetCore(EmulatorOffer core, CancellationToken stop) => Loads(async end =>
        Emulators(Drives()).All.FirstOrDefault(one => one.Info.Name == "RetroArch") is { CoreFolder: { } cores } ? await Loader.Core(core, cores, end).ConfigureAwait(false) : new SetupResult(Say.It("RetroArch is not there any more.")), stop);

    // For the page "This PC". Reads the folders of the PC games, so beside the screen.
    internal Task<PcFacts> LookAtPc(CancellationToken stop)
    {
        var library = View.Library;
        return Task.Run(() =>
        {
            var resolve = library.Resolver();
            var titles = library.Games.ToDictionary(game => game.Id, game => game.Shown, StringComparer.Ordinal);
            (string, string)[] games = [.. library.Installations.Where(i => i.Source is LibrarySources.Steam or LibrarySources.Local && i.State == InstallState.Ready && i.Folder != "")
                .Select(i => (titles.GetValueOrDefault(resolve(i.GameId), i.Title), i.Folder))];
            return OperatingSystem.IsWindows() ? PcLook.Read(games, stop) : throw new PlatformNotSupportedException();
        }, stop);
    }

    // The library with the copy of this game that starts. The newest state of it, not that of the screen.
    private LibrarySnapshot Seen(string id) => opening.GetAwaiter().GetResult().Book.Now.For(hidden, id);

    // Which launchers were hidden when a game began. Its save belongs to that copy, also when the player shows or hides one while it runs.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Launchers> startedWith = new(StringComparer.Ordinal);
    internal void Starts(string id) => startedWith[id] = hidden;

    // In every picture of home, so the cheap question comes first.
    internal StartProblem? NeverStarts(Game game) => EmulatedStart.Never(emulation.Value, game.Console) is { } never && IsEmulated(game) ? never : null;

    // On a worker. The emulators are looked for again each time, so a BIOS file that was just copied counts.
    internal StartProblem? Problem(Game game)
    {
        var seen = Seen(game.Id);
        if (LibraryGames.Emulated(seen, game.Id) is not { } installation) return FileCheck.OnDisk(game) ?? Mended(game.Id);
        var installed = Emulators(Drives()).All;
        var (launch, problem) = EmulatedStart.Now(emulation.Value, installed, installation.Console, installation.SourceKey);
        if (launch != null) checkedStarts[game.Id] = launch = Looks.On(launch, installed, emulation.Value.System(installation.Console)?.Name ?? "",
            OptionOf(seen, game.Id, TvLookRule.Option), OptionOf(seen, game.Id, TvLookRule.FrameOption), StartLineOf(seen, game.Id), ScreenOf(seen, game.Id));
        else checkedStarts.TryRemove(game.Id, out _);
        // The emulator and the file were just seen, so there is nothing left to look for.
        return problem ?? (launch == null ? FileCheck.OnDisk(game) : null);
    }

    // A change of its mods that was cut off is taken back before the game starts. When that cannot be done, the player decides.
    private StartProblem? Mended(string id) => Mods.Unfinished(id) && ModFolderOf(id, Seen(id), opening.GetAwaiter().GetResult().Book.Now) is var (place, _) && Mods.Mend(id, place) is { } problem
        ? new(problem + " " + Say.It("Without all of its mods a game can lose things from a save."), MayRun: true) : null;

    // Screen, HDR and sound of this game. Empty for nearly every game.
    // Whether it stands still under the menu. Null: as in the settings.
    internal bool? Pauses(string id) => GamePause.Read(OptionOf(View.Library, id, GamePause.Option));

    internal Dictionary<string, string> PcOptions(string id) => View.Library.Options.Where(o => o.GameId == id && PcForGame.All.Contains(o.Name)).ToDictionary(o => o.Name, o => o.Value);

    private static string? StartLineOf(LibrarySnapshot library, string id) => library.Options.FirstOrDefault(o => o.GameId == id && o.Name == StartLine.Option)?.Value;

    // The game with the start that Problem has looked at. Without one it stays as the last search left it.
    // With what the player added to its start, whichever way the start was found.
    internal Game Checked(Game game) => StartLine.Parse(StartLineOf(View.Library, game.Id))
        .On(checkedStarts.TryGetValue(game.Id, out var launch) && IsEmulated(game) ? With(game, launch) : game, IsEmulated(game));

    // Never in a test run, whatever its settings say.
    internal bool MayAskAchievements => !probe;

    // Whether the player gave a key. Asked on a worker, because Windows keeps them.
    internal Task<bool> HasAchievementKey() => Task.Run(() => Online.HasKey);

    private OnlineAchievements Online
    {
        get
        {
            lock (webs) return online ??= probe ? new(new(new NoInternet()), TimeProvider.System, progress == null ? new NoKeys() : new ProbeKeys(), folder)
                : new(Web, TimeProvider.System, OperatingSystem.IsWindows() ? new CredentialStore() : new NoKeys(), folder);
        }
    }

    // Sets and notes of the mods. Mods are only moved while no program of that folder runs.
    internal Integrations.Mods.ModSwitch Mods => LazyInitializer.EnsureInitialized(ref mods, () => new(Path.Combine(folder, "mods"), place =>
    {
        if (!OperatingSystem.IsWindows()) return true; // Nobody can say it there yet, so nothing is moved.
        var programs = RunningPrograms.List();
        return Integrations.Mods.ModSwitch.Runs(place, programs) || Integrations.Mods.ModSwitch.Runs(RealFolder.Of(place), programs);
    }));
    private Integrations.Mods.ModSwitch? mods;
    internal Integrations.Mods.ModSets ModSets => LazyInitializer.EnsureInitialized(ref modSets, () => new(Path.Combine(folder, "mods")));
    private Integrations.Mods.ModSets? modSets;

    // The folder of a PC game that is there right now, and those of all other games. Null: it has none.
    internal (string Folder, string[] Others)? ModFolderOf(string id) => View is var view ? ModFolderOf(id, view.Library, view.All) : null;
    private static (string Folder, string[] Others)? ModFolderOf(string id, LibrarySnapshot library, LibrarySnapshot all)
    {
        var places = new LibraryPlaces(library);
        var resolve = library.Resolver();
        var own = library.Installations.Where(i => resolve(i.GameId) == id && places.Counts(i));
        return places.InOrder(own, library.Games.FirstOrDefault(g => g.Id == id)?.UserInstallation).FirstOrDefault() is { State: InstallState.Ready, Source: not LibrarySources.Emulated, Folder.Length: > 3 } at
            ? (at.Folder, all.FoldersOfOthers(id)) : null;
    }

    // Whether a game that nobody keeps up to date has a newer version. Launchers do that for their own games.
    internal Task<GameUpdate?> Update(string id, bool ask, CancellationToken stop)
    {
        var (library, view) = (View.Library, View);
        return Task.Run(async () => PortOf(id, library) is var (project, version) ? await PortUpdates.Of(project, version, ask && lookUp, stop).ConfigureAwait(false)
            : SteamOf(id, library, view) is var (app, place) ? await Updates.Of(app, place, ask && lookUp, stop).ConfigureAwait(false) : null, stop);
    }

    // What the last search has found, without asking anybody. For the line at the title of a game.
    internal GameUpdate? UpdateOf(string id) => found.Found.GetValueOrDefault(id);
    internal string? UpdatesLine(bool seen) => found.Line(seen);
    // The page of a game has looked for itself.
    internal void LearnUpdate(string id, GameUpdate? update)
    {
        if (found.Learn(id, update)) Task.Run(() => Publish(opening.Result.Book));
    }
    private readonly UpdateSearch found;

    // Games from a folder of the player and ports. Launchers keep their own ones up to date.
    private string[] Updatable()
    {
        var view = View;
        var resolve = view.Library.Resolver();
        var own = view.Library.Installations.Where(i => i.State == InstallState.Ready && i.Source is LibrarySources.Local or LibrarySources.Recomp).Select(i => resolve(i.GameId)).ToHashSet(StringComparer.Ordinal);
        return [.. view.Games.Games.Select(game => game.Id).Where(own.Contains)];
    }

    // The project of a port and the version that lies here.
    private (string Project, string Version)? PortOf(string id, LibrarySnapshot library)
    {
        var places = new LibraryPlaces(library);
        var resolve = library.Resolver();
        var own = library.Installations.Where(i => resolve(i.GameId) == id && places.Counts(i));
        return places.InOrder(own, library.Games.FirstOrDefault(g => g.Id == id)?.UserInstallation).FirstOrDefault() is { State: InstallState.Ready, Source: LibrarySources.Recomp } at &&
            Integrations.Updates.PortUpdates.Installed(at.SourceKey, at.Folder, RecompLaunchers(GameFolders.Find(Drives(), this.own.All).Folders)) is { } version ? (at.SourceKey, version) : null;
    }

    private static RecompPlace[] RecompLaunchers(IEnumerable<GameRoot> roots) => RecompPlaces.Find(roots.Select(root => root.Folder), Special(System.Environment.SpecialFolder.ApplicationData),
        Special(System.Environment.SpecialFolder.LocalApplicationData), Path.Combine(Special(System.Environment.SpecialFolder.UserProfile), "Downloads"));
    private static string Special(System.Environment.SpecialFolder folder) => System.Environment.GetFolderPath(folder);

    private Integrations.Updates.PortUpdates PortUpdates => LazyInitializer.EnsureInitialized(ref portUpdates, () => new(Web, TimeProvider.System, folder));
    private Integrations.Updates.PortUpdates? portUpdates;

    internal Task RefuseUpdate(string id, DateOnly update)
    {
        var (library, view) = (View.Library, View);
        return Task.Run(() => PortOf(id, library) is var (project, _) ? PortUpdates.Refuse(project, update) : SteamOf(id, library, view) is var (app, _) ? Updates.Refuse(app, update) : Task.CompletedTask);
    }

    private Integrations.Updates.GameUpdates Updates => LazyInitializer.EnsureInitialized(ref updates, () => new(Web, TimeProvider.System, folder));
    private Integrations.Updates.GameUpdates? updates;

    // The number of the game on Steam and its folder, for a game that starts from a folder of the player and is nowhere from a launcher.
    private (uint App, string Folder)? SteamOf(string id, LibrarySnapshot library, LibraryView view)
    {
        var places = new LibraryPlaces(library);
        var resolve = library.Resolver();
        var own = library.Installations.Where(i => resolve(i.GameId) == id && places.Counts(i)).ToArray();
        if (own.Length == 0 || own.Any(i => i.Source != LibrarySources.Local)) return null;
        if (places.InOrder(own, library.Games.FirstOrDefault(g => g.Id == id)?.UserInstallation).FirstOrDefault() is not { State: InstallState.Ready } at) return null;
        // What lies in the folder is sure. What was found by the name counts only when nothing speaks against it.
        if (uint.TryParse(AppId(id, at.Folder, library), out uint app) && app != 0) return (app, at.Folder);
        return view.Text(id)?.Doubtful != true && view.SteamNumber(id) is { } found ? (found, at.Folder) : null;
    }

    private System.Net.Http.HttpClient Web { get { lock (webs) return web ??= GameLookup.CreateClient(); } }

    // First what lies on this PC and is kept, then what the internet says, see AchievementLook. The files are those of the place that
    // starts. Count is the setting for looking up games: Steam tells everybody how many there are, without a key.
    internal AchievementLook Achievements(string id, bool count)
    {
        var (library, all) = (View.Library, View.All);
        bool ask = count && lookUp;
        totals ??= new(Web, TimeProvider.System, folder);
        SteamStats.Found? steam = null;
        return new(stop =>
        {
            var (here, question) = AchievementsOf(id, library, all, stop);
            // A game of Steam: Steam's own files know its list, what was earned and the names of the pictures.
            steam = here == null ? SteamsOwn(id, library) : null;
            return (here ?? steam?.All, question);
        }, (found, stop) => steam is { } own && ReferenceEquals(found, own.All) ? Task.FromResult(new CountedAchievements(own.All, own.Pictures)) : totals.Count(found, ask, stop), Online);
    }

    // What lies on this PC and what is kept, without asking anybody. For a worker that goes through many games.
    internal Func<string, CancellationToken, Task<GameAchievements?>> AchievementsKept()
    {
        var (library, all) = (View.Library, View.All);
        var count = totals ??= new(Web, TimeProvider.System, folder);
        return async (id, stop) =>
        {
            var look = new AchievementLook(end => AchievementsOf(id, library, all, end) is var (here, question) ? (here ?? SteamsOwn(id, library)?.All, question) : default, (found, _) => Task.FromResult(found), Online);
            await look.First(stop).ConfigureAwait(false);
            return await count.Complete(look.Now?.All, false, stop).ConfigureAwait(false);
        };
    }

    // Games of this PC, and old ones that were played: thousands of others have nothing to say. Those played last come first.
    internal Game[] WithAchievements(SessionFiles sessions)
    {
        var view = View;
        return [.. view.Games.Games.Select(game => (Game: game, Played: PlayTime.With(sessions.Played(DateTimeOffset.Now, view.Parts(game.Id)), view.Before(game.Id), DateTimeOffset.Now)))
            .Where(one => one.Played != null || Consoles.Of(one.Game) is Consoles.Pc or PriorGame.Recompilation).OrderByDescending(one => one.Played?.Last).Select(one => one.Game)];
    }

    // Looks at the files of the running game until it is stopped. Null: nothing on this PC can say anything about it.
    internal Task? WatchAchievements(string id, Action<Achievement[], GameAchievements> news, CancellationToken stop)
    {
        var (library, all) = (View.Library, View.All);
        return Task.Run(async () =>
        {
            if (Place(id, library, all) is not { At: { State: InstallState.Ready } at } place || !LibrarySources.InFolders(at.Source) || !search && progress == null) return;
            var local = new LocalAchievements(ProgressPlaces, TimeProvider.System, progress ?? Special(System.Environment.SpecialFolder.ApplicationData));
            await new ProgressWatch(() => local.Files(at.Folder, place.Others, place.Copies, stop), () => local.Read(at.Folder, place.Others, place.Copies, "english", stop), TimeProvider.System).Run(news, stop).ConfigureAwait(false);
        }, stop);
    }

    // The place that starts, the folders of all other games, and those of its other places.
    private static (StoredInstallation At, string[] Others, string[] Copies)? Place(string id, LibrarySnapshot library, LibrarySnapshot all)
    {
        var places = new LibraryPlaces(library);
        var resolve = library.Resolver();
        if (library.Games.FirstOrDefault(g => g.Id == id) is not { } game) return null;
        var own = library.Installations.Where(i => resolve(i.GameId) == id && places.Counts(i)).ToArray();
        return places.InOrder(own, game.UserInstallation).FirstOrDefault() is not { } at ? null
            : (at, all.FoldersOfOthers(id), [.. own.Where(i => i.Id != at.Id && LibrarySources.InFolders(i.Source)).Select(i => i.Folder)]);
    }

    private (GameAchievements? Here, OnlineQuestion? Question) AchievementsOf(string id, LibrarySnapshot library, LibrarySnapshot all, CancellationToken stop)
    {
        var places = new LibraryPlaces(library);
        var resolve = library.Resolver();
        if (library.Games.FirstOrDefault(g => g.Id == id) is not { } game) return default;
        var own = library.Installations.Where(i => resolve(i.GameId) == id && places.Counts(i)).ToArray();
        if (places.InOrder(own, game.UserInstallation).FirstOrDefault() is not { } at) return default;
        var steam = at.Source == LibrarySources.Steam ? at : own.FirstOrDefault(i => i.Source == LibrarySources.Steam);
        // A copy that starts without Steam can have its progress there too.
        var question = at.Source == LibrarySources.Emulated ? new OnlineQuestion(game.Shown, at.Console, at.SourceKey) : steam != null ? new(game.Shown, SteamId: steam.SourceKey) : null;
        // What RPCS3 has written. No service knows these.
        if (at is { Source: LibrarySources.Emulated, State: InstallState.Ready, Console: Rpcs3Trophies.Console }) return (Emulators(Drives()).All.FirstOrDefault(one => one.Info.Name == "RPCS3")?.InstalledFolder is { } installed
            ? Rpcs3Trophies.Read(EmulatedStart.PlaceOf(emulation.Value, at.Console, at.SourceKey), installed, TimeProvider.System.GetUtcNow(), stop) : null, null);
        if (at.State != InstallState.Ready || !LibrarySources.InFolders(at.Source) || !search && progress == null) return (null, question);
        return (new LocalAchievements(ProgressPlaces, TimeProvider.System, progress ?? Special(System.Environment.SpecialFolder.ApplicationData))
            .Read(at.Folder, all.FoldersOfOthers(id),
                own.Where(i => i.Id != at.Id && LibrarySources.InFolders(i.Source)).Select(i => i.Folder), "english", stop), question);
    }

    // Null when another copy of the game starts, or when Steam has noted nothing about it on this PC. A test run never looks into the real Steam.
    private SteamStats.Found? SteamsOwn(string id, LibrarySnapshot library) => search && Place(id, library, library) is { At: { Source: LibrarySources.Steam, State: InstallState.Ready } at } && Steam() is { } steam
        ? SteamStats.Read(steam.Folder, at.SourceKey, "english") : null;

    private string[] ProgressPlaces() => progress != null ? ProgressFolders.Usual(progress, Path.Combine(progress, "Public"))
        : ProgressFolders.Usual(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonDocuments));

    // For the backups, from their worker: with the start that is really used, and also for a hidden game that has just ended.
    internal SaveGame? ForSaves(string id)
    {
        var now = opening.GetAwaiter().GetResult().Book.Now;
        id = now.Resolver()(id);
        now = SaveGame.Known(now, id);
        // The copy that is played, not one of a launcher that the player has hidden. Which one that was stays with the last start.
        var played = now.For(startedWith.GetValueOrDefault(id, hidden), id);
        if (LibraryGames.Shown(played).FirstOrDefault(g => g.Id == id) is not { } game) return null;
        // All others count as they are, hidden launcher or not: their saves can lie in the same folder.
        Game[] all = [.. LibraryGames.Shown(now).Select(g => g.Id == id ? game : g)];
        var emulated = LibraryGames.Emulated(played, id);
        if (emulated != null && checkedStarts.TryGetValue(id, out var launch)) game = With(game, launch);
        var resolve = now.Resolver();
        return SaveGame.Of(game, [.. now.Aliases.Select(a => a.OldId).Where(old => resolve(old) == id)],
            now.Installations.FirstOrDefault(i => i.Source == LibrarySources.Steam && resolve(i.GameId) == id)?.SourceKey ??
                (emulated == null ? AppId(id, game.InstallFolder, now) : null), all,
            emulated == null ? null : EmulatedStart.TitleId(emulation.Value, emulated.Console, emulated.SourceKey));
    }

    // Its Steam id, by the files in its folder. They do not change while Sofaro runs.
    // Without an id it is the game that lies in this folder.
    private string? AppId(string? id, string folder, LibrarySnapshot now)
    {
        if (folder.Length == 0) return null;
        if (appIds.TryGetValue(folder, out var known)) return known;
        id ??= now.Installations.FirstOrDefault(i => i.Source != LibrarySources.Emulated && string.Equals(i.Folder, folder, StringComparison.OrdinalIgnoreCase))?.GameId ?? "";
        var app = LocalAppId.Find(folder, now, id, default);
        // The player can join the places later, and a drive can come back, so neither is remembered.
        return app.Problem != null || app.Id == null && !Directory.Exists(folder) ? null : appIds[folder] = app.Id;
    }

    private static Game With(Game game, FoundLaunch launch) => game with
        { Executable = launch.Program, Arguments = launch.Arguments, ProcessName = launch.ProcessName, ViaLauncher = launch.ViaLauncher, Exclude = launch.Exclude };

    // Whether a controller may send keys to it: none of its places has a guard against cheating, neither by its files nor by its name. It reads the disk. An emulator knows controllers.
    internal bool MayGetKeys(string id)
    {
        var library = View.Library;
        var resolve = library.Resolver();
        id = resolve(id);
        if (!OperatingSystem.IsWindows() || LibraryGames.Emulated(library, id) != null) return false;
        var places = library.Installations.Where(at => resolve(at.GameId) == id).ToArray();
        return places.Length > 0 && !places.Any(at => Integrations.Guards.GuardedGames.Listed(at.Source == LibrarySources.Steam ? at.SourceKey : null, at.Title)) && !Integrations.Guards.GuardedGames.Listed(null, View.Title(id)) &&
            places.Where(at => at.State == InstallState.Ready).ToArray() is { Length: > 0 } ready && !ready.Any(at => AntiCheat.Perhaps(at.Folder, default));
    }

    // The program that was really started: an emulator installed after the last search does not stand in the list yet.
    internal bool DrawsWithOpenGl(Game game) => emulation.Value.DrawsWithOpenGl(Checked(game).Executable);

    internal bool IsEmulated(Game game) => LibraryGames.Emulated(View.Library, game.Id) != null;

    private FoundEmulators Emulators(string[] drives) =>
        InstalledEmulators.Find(emulation.Value, EmulationFolders.Emulators(emulation.Value, drives) is var found ? found with { Folders = [.. found.Folders, EmulatorsPlace] } : found, UserFolders.Current()); // Those of the player come first.

    private string[] Drives() => drive != null ? [drive] : [.. DriveInfo.GetDrives()
        .Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady).Select(drive => drive.RootDirectory.FullName)];

    private static SteamPlace? Steam() => OperatingSystem.IsWindows() && SteamFolder.Find() is { } steam ? new(steam.Folder, steam.Program) : null;
    private static EpicPlace? Epic() => OperatingSystem.IsWindows() && StoreFolders.Epic() is var epic ? new(epic.Shared, epic.Own, epic.Program) : null;

    // Games that appear while Sofaro is open

    private volatile LibraryWatch? watch;
    private readonly ReturnRule returns = new();
    private static readonly string[] EverySource = [LibrarySources.Steam, LibrarySources.Epic, LibrarySources.Gog, LibrarySources.Xbox, LibrarySources.Recomp, LibrarySources.Local, LibrarySources.Emulated];
    private long began; // When the search that runs has begun.
    private readonly EarlierMarks earlier = new(); // Only used by the search that runs.
    private string[]? searching; // The sources of the search that runs, null for all.
    private bool watching;

    // Once per frame. Wanted is the setting of the player, free means that no game runs or starts.
    internal void Watch(bool wanted, bool free, bool focused)
    {
        if (!search || !Whole || !OperatingSystem.IsWindows()) return;
        watching = wanted && free;
        if (wanted) watch ??= new(EverySource, Watched, line => GD.Print(line), real: RealFolder.Of, lists: InRegistry);
        if (watch == null) return;
        watch.Run(watching);
        watch.Front = focused;
        if (returns.Frame(watching, focused, Ticks)) watch.Return();
    }

    private static long Ticks => System.Environment.TickCount64;

    // On a worker, like the one below.
    private WatchedFolder[] Watched() => OperatingSystem.IsWindows()
        ? WatchedPlaces.Of(Drives(), emulation.Value, Steam(), Epic(), RealFolder.Of, folder => !OperatingSystem.IsWindows() || DriveKind.CanBeTakenAway(folder), own.All) : [];

    // The games of GOG and of the Xbox app stand in no file.
    private static (string Source, string? State)[] InRegistry() => OperatingSystem.IsWindows()
        ? [(LibrarySources.Gog, StoreFolders.Gog() is { } games ? string.Join('\n', games) : null),
            (LibrarySources.Xbox, StoreFolders.Xbox() is { } apps ? string.Join('\n', apps.Select(app => $"{app.Package} {app.Folder} {XboxGames.IsThere(app.Folder)}")) : null)] : [];

    // Only: the sources that have news, null for all of them.
    private IEnumerable<IGameSource> Sources(LibraryBook book, string[]? only)
    {
        bool Wanted(string source) => only?.Contains(source) != false;
        if (only == null && !book.Now.FileTaken) yield return new GamesFile(folder);
        if (!search || !OperatingSystem.IsWindows()) yield break;
        if (Wanted(LibrarySources.Steam)) yield return new SteamGames(Steam, () => [.. Stored(LibrarySources.Steam).Select(i => (i.SourceKey, i.Folder))]);
        if (Wanted(LibrarySources.Epic)) yield return new EpicGames(Epic, () => EpicGames.Known(book.Now), RealFolder.Of);
        if (Wanted(LibrarySources.Gog)) yield return new GogGames(() => OperatingSystem.IsWindows() ? StoreFolders.Gog()?.Select(game => new GogEntry(game.Id, game.Name, game.Folder, game.Program, game.Arguments, game.DependsOn)).ToArray() : [], RealFolder.Of);
        if (Wanted(LibrarySources.Xbox)) yield return new XboxGames(() => OperatingSystem.IsWindows() ? StoreFolders.Xbox()?.Select(game => new XboxEntry(game.Package, game.Title, game.Folder, game.Programs)).ToArray() : [],
            Path.Combine(Special(System.Environment.SpecialFolder.Windows), "explorer.exe"), RealFolder.Of);
        var drives = new Lazy<string[]>(Drives);
        var mine = own.All;
        var roots = new Lazy<GameRoots>(() => GameFolders.Find(drives.Value, mine, folder => EmulationFolders.IsConsole(emulation.Value, folder)));
        // Before the local folders: the first source names a game that both find, and a launcher knows its real title.
        if (Wanted(LibrarySources.Recomp)) yield return new RecompGames(() => RecompLaunchers(roots.Value.Folders),
            // A list of a launcher still names what lies in a folder that the player has taken off. All others come back as soon as they are there again.
            () => RecompGames.Known(LibraryEdits.Without(book.Now, left.All, own.All)), RealFolder.Of);
        if (Wanted(LibrarySources.Local)) yield return new LocalGames(() => roots.Value, () => Known(LibrarySources.Local), RealFolder.Of, TimeProvider.System);
        if (Wanted(LibrarySources.Emulated)) yield return new EmulatedGames(emulation.Value, () => EmulationFolders.Games(emulation.Value, drives.Value, mine), () => Emulators(drives.Value),
            // One that was deleted and is copied again has to be whole first, like any new one.
            () => [.. Stored(LibrarySources.Emulated).Where(i => i.State != InstallState.Missing).Select(i => i.SourceKey)], RealFolder.Of, remembered: Path.Combine(folder, "lookup", "consoles.json"));

        IEnumerable<StoredInstallation> Stored(string source) => book.Now.Installations.Where(i => i.Source == source);
        string[] Known(string source) => [.. Stored(source).Select(i => i.SourceKey)];
    }

    public void Dispose()
    {
        found.End();
        loads.Cancel();
        try { lastLoad.Wait(2000); } catch (AggregateException) { } // It takes away what it has loaded so far.
        closing.Cancel();
        steamArt?.Dispose();
        grid?.Dispose();
        moreCovers?.Dispose();
        web?.Dispose();
        watch?.Dispose();
        stop?.Cancel();
        if (copying is { IsCompleted: false }) copyStop!.Cancel();
        internet?.Dispose();
        Keep?.Dispose();
        Names?.Save();
        // What was learned a moment ago. It does nothing when everything is written.
        try { if (Whole) opening.Result.Facts.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { GD.PushError($"game-facts.json: {error.Message}"); }
        // The import stops at the next folder. A started save is finished, or undone at the next start.
        bool quiet = false;
        try { quiet = Task.WaitAll([edits, import ?? Task.CompletedTask, lumen?.Busy ?? Task.CompletedTask, copying ?? Task.CompletedTask, rest ?? Task.CompletedTask], TimeSpan.FromSeconds(3)); }
        catch (AggregateException) { quiet = true; }
        if (quiet && opening.IsCompletedSuccessfully) opening.Result.File.Dispose();
    }
}
