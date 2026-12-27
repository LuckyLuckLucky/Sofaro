using Sofaro.Core;
using Sofaro.Integrations.Covers;
using Sofaro.Integrations.Facts;
using Sofaro.Integrations.Igdb;

namespace Sofaro.Integrations.Lookup;

// Later: so many games got no answer this time and are asked again by the next run.
public sealed record LookupResult(int Covers, int Facts, int Later, string[] Problems);

// Fetches missing covers and facts, on a worker and never needed for the start. Files that are there are used as they
// are, so without internet nothing changes. Keep one object for the session: it remembers which sources need a break.
// Only one Run at a time.
public sealed class GameLookup
{
    private const string LibretroSource = "libretro", SteamSource = "steam", SteamCover = "steam-cover", SteamId = "steam-id", SteamTitle = "steam-title";
    private const int SaveEvery = 25, DiskPatience = 3, VideoDays = 30;

    private readonly CoverFolder folder;
    private readonly CoverNotes notes;
    private readonly CoverOrigins origins;
    private readonly LibretroCovers libretro;
    private readonly SteamStore steam;
    private readonly IgdbLookup? igdb;
    private readonly IgdbClient? client;
    private readonly MissLedger ledger;
    private readonly FactsFile facts;
    private readonly StoreLocale locale;
    private readonly TimeProvider clock;
    private readonly string[] regions;
    private readonly Lock saving = new();
    private readonly Func<long> free;
    private readonly string profile;
    private int covers, found, later, diskFailures;
    private string? disk;
    private bool recovered;

    // Http comes from CreateClient, or from a test. Profile is the folder with "covers" in it.
    public GameLookup(HttpClient http, TimeProvider clock, string profile, FactsFile facts, StoreLocale locale, ISecretStore? secrets = null, NamesFile? names = null)
        : this(http, clock, profile, facts, locale, () => Space.Free(profile), secrets, names) { }

    internal GameLookup(HttpClient http, TimeProvider clock, string profile, FactsFile facts, StoreLocale locale, Func<long> free, ISecretStore? secrets = null, NamesFile? names = null)
    {
        this.free = free;
        this.profile = profile;
        this.facts = facts;
        this.locale = locale;
        this.clock = clock;
        var cache = Path.Combine(profile, "lookup");
        notes = new(Path.Combine(cache, "covers-new.txt"));
        folder = new(profile, notes.Add);
        ledger = new(Path.Combine(cache, "misses.json"), clock);
        origins = new(Path.Combine(cache, "cover-origins.json"));
        libretro = new(http, clock, cache, folder);
        steam = new(http, clock, locale);
        // Without a key of the player there is no IGDB, and nothing is missing that was promised.
        if (secrets != null) igdb = new(client = new(http, clock, secrets), new(client, clock, cache), facts, clock, names);
        regions = ThumbnailIndex.RegionsOf(locale.Country);
    }

    public static HttpClient CreateClient() => WebSource.CreateClient();

    // The games of a console whose names come near to what the player types, the best first. Also while Run runs. Null: there is no
    // list of this console. Without online nobody is asked.
    public async Task<NameHit[]?> Typed(string console, string text, bool online, CancellationToken stop) => igdb == null ? null : await igdb.Typed(console, text, online, stop).ConfigureAwait(false);

    // Changed gets the id of every game with a new cover or new facts, from any thread. Choice is what the player said about a game.
    public async Task<LookupResult> Run(LookupPlan plan, Action<string>? changed, CancellationToken stop, Func<string, DatabaseChoice?>? choice = null)
    {
        covers = found = later = diskFailures = 0;
        disk = null;
        if (!recovered) notes.Recover(folder, facts);
        recovered = true;
        Room();
        try
        {
            // Side by side, so trouble with one does not hold up the other.
            await Task.WhenAll(
                Task.Run(() => Emulated(plan.Covers, changed, stop), stop),
                Task.Run(async () =>
                {
                    await Pc(plan.Facts, changed, stop).ConfigureAwait(false);
                    // Only now it is known whether the numbers in the folders are right.
                    await Igdb([], [.. plan.Facts.Where(question => question.Names == null || facts.Of(question.GameId) is { Title: null } known && known.SteamId == question.SteamId)], changed, stop, choice).ConfigureAwait(false);
                }, stop),
                Task.Run(() => Igdb(plan.Old, [], changed, stop, choice), stop)).ConfigureAwait(false);
        }
        finally { Save(); }
        return new(covers, found, later, [.. libretro.Problems.Concat(steam.Problems).Concat(client?.Problems ?? []).Concat(new[] { disk }.OfType<string>())]);
    }

    private Task Igdb(CoverQuestion[] old, FactsQuestion[] pc, Action<string>? changed, CancellationToken stop, Func<string, DatabaseChoice?>? choice) => igdb == null ? Task.CompletedTask : Guarded(async () =>
    {
        var (some, open) = await igdb.Run(old, pc, id => changed?.Invoke(id), Save, stop, choice).ConfigureAwait(false);
        Interlocked.Add(ref found, some);
        Interlocked.Add(ref later, open);
    });

    private async Task Emulated(CoverQuestion[] questions, Action<string>? changed, CancellationToken stop)
    {
        int asked = 0;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        // One console after the other: its lists can hold more than 10,000 names and are needed only for this time.
        foreach (var console in questions.GroupBy(q => q.Console))
        {
            if (LibretroConsoles.Of(console.Key) is not { } collections) continue;
            var missing = console.Where(q =>
            {
                stop.ThrowIfCancellationRequested();
                return ledger.Due(LibretroSource, q.GameId, Places(q)) && !Covered(q.GameId, q.Joined);
            }).ToHashSet();
            // Also for games with a cover: under the same name lie their title screen and a scene.
            var unnamed = console.Select(q => (Question: q, Asked: PictureNames.Question(Question(q)))).Where(q => facts.PicturesOf(q.Question.GameId) is not { } names || names.Asked != q.Asked || names.Due(today)).ToArray();
            if (missing.Count == 0 && unnamed.Length == 0 && !console.Any(q => Wrong(q) != null)) continue;
            // The lists are read now anyway, so everything they did not have is looked up in them too.
            unnamed = [.. unnamed, .. console.Select(q => (Question: q, Asked: PictureNames.Question(Question(q)))).Where(q => facts.PicturesOf(q.Question.GameId) is { Names.Length: 0 } names && names.Asked == q.Asked && !names.Due(today) && names.Missed != today)];
            List<(string, ThumbnailIndex?)> lists = [];
            foreach (var collection in collections) lists.Add((collection, await libretro.Index(collection, stop).ConfigureAwait(false)));
            stop.ThrowIfCancellationRequested();
            Name(unnamed, lists, missing);
            var open = console.Select(q => (Question: q, Instead: Wrong(q))).Where(q => q.Instead != null || missing.Contains(q.Question)).ToArray();
            await Parallel.ForEachAsync(open, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = stop }, async (one, token) =>
            {
                var question = one.Question;
                await Guarded(async () =>
                {
                    var state = await libretro.Find(question.GameId, question.Names, lists, regions, one.Instead, one.Instead != null && facts.DoubtedCover(question.GameId) == one.Instead, (mark, from) =>
                    {
                        origins.Set(question.GameId, mark, PictureNames.Question(Question(question)), from);
                        facts.SetFoundCover(question.GameId, mark);
                    }, token).ConfigureAwait(false);
                    Remember(state, LibretroSource, question.GameId, Places(question));
                    if (state != LookupState.Done) return;
                    Interlocked.Increment(ref covers);
                    changed?.Invoke(question.GameId);
                }).ConfigureAwait(false);
                if (Interlocked.Increment(ref asked) % SaveEvery == 0) Save();
            }).ConfigureAwait(false);
        }
    }

    // Under which names the pictures of these games lie. Before new ones take the place of the old ones, the old ones say what the
    // covers and pictures of today show, and that has to be on the disk first.
    private void Name((CoverQuestion Question, string Asked)[] games, List<(string, ThumbnailIndex?)> lists, HashSet<CoverQuestion> missing)
    {
        List<(string Id, PictureNames Names)> next = [];
        foreach (var (question, asked) in games)
        {
            var id = question.GameId;
            if (LibretroCovers.Names(asked, question.Names, lists, regions) is not { } names)
            {
                if (!missing.Contains(question)) Interlocked.Increment(ref later); // The others are counted with their cover.
                continue;
            }
            next.Add((id, names.Names.Length > 0 ? names : names with { Missed = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime) }));
            if (facts.PicturesOf(id) is not { Names.Length: > 0 } before) continue;
            if (facts.FoundCover(id) is { } mark) origins.Learn(id, mark, before);
            GamePictures.Learn(profile, id, before);
        }
        try { origins.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Then the names of games that had some change in the next run.
            disk = $"The search could not be saved: {error.Message}";
            Interlocked.Add(ref later, next.RemoveAll(one => facts.PicturesOf(one.Id) is { Names.Length: > 0 }));
        }
        foreach (var (id, names) in next) facts.SetPictures(id, names);
    }

    // The checksum of the cover when Sofaro found it for another question or took it from a doubtful entry of Playnite, and it is time to ask for the right one.
    private string? Wrong(CoverQuestion question)
    {
        var id = question.GameId;
        var mark = facts.DoubtedCover(id);
        if (mark == null && (facts.FoundCover(id) is not { } found || facts.PicturesOf(id) is not { } names || names.Asked != PictureNames.Question(Question(question)) ||
            !origins.Wrong(id, mark = found, names)) || !ledger.Due(LibretroSource, id, Places(question))) return null;
        // By now the player can have put another one there.
        try { return folder.Is(id, mark) ? mark : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // Whether the case shows a cover, its own or the one of a joined game. That one can be the player's, and a found one would hide it.
    private bool Covered(string id, string[] joined) => folder.Has(id) || joined.Any(folder.Has);

    // With the collections that are searched. When a console gets another one, what was missed is asked again.
    private static string Places(CoverQuestion question) => string.Join('+', LibretroConsoles.Of(question.Console) ?? []) + "|" + Question(question);
    private static string Question(CoverQuestion question) => question.Console + "|" + string.Join('|', question.Names);

    private async Task Pc(FactsQuestion[] questions, Action<string>? changed, CancellationToken stop)
    {
        int asked = 0;
        foreach (var question in questions)
        {
            stop.ThrowIfCancellationRequested();
            await Guarded(async () =>
            {
                if (await One(question, stop).ConfigureAwait(false)) changed?.Invoke(question.GameId);
            }).ConfigureAwait(false);
            if (++asked % SaveEvery == 0) Save();
        }
    }

    private async Task<bool> One(FactsQuestion question, CancellationToken stop)
    {
        var id = question.GameId;
        // The store has another game under the number in the folder. Known from the last time.
        if (question is { Names: not null, SteamId: { } doubted } && !ledger.Due(SteamId, id, $"{doubted}")) question = question with { SteamId = null, Names = null };
        var known = facts.Of(id);
        // Its number was certain and is not to be seen any more: the drive is not connected, or there was nothing better under the title.
        if (known is { Title: null } && question.SteamId == null && (question.Away || !ledger.Due(SteamTitle, id, $"{question.Title}|{locale.Country}")))
            question = question with { SteamId = known.SteamId };
        // Another country can sell what this one does not.
        var asked = $"{question.SteamId?.ToString() ?? question.Title}|{locale.Country}";
        // Facts of another question: the title changed, or its id is known by now. All of it stays, with the cover, until the
        // whole new answer is there. Trouble is no answer.
        GameFacts? old = null;
        if (known != null && (question.SteamId is { } sure ? known.SteamId != sure : known.Title != question.Title)) (old, known) = (known, null);
        // The address of a trailer changes from time to time. A clock that was set back must not keep an old one for years.
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        bool wantVideo = question.SteamId != null && !(known?.VideoAsked is { } day && Math.Abs(today.DayNumber - day.DayNumber) < VideoDays);
        bool wantFacts = known is not { Whole: true } || known.Language != locale.Language || wantVideo;
        bool wantCover = !Covered(id, question.Joined);
        if (!wantFacts && !(wantCover && ledger.Due(SteamCover, id, asked))) return false;
        if (!ledger.Due(SteamSource, id, asked)) return false;

        uint app;
        if ((question.SteamId ?? known?.SteamId) is { } number) app = number;
        else
        {
            var hit = await steam.Search(question.Title, stop).ConfigureAwait(false);
            if (old is { Title: null } && hit.Result != WebResult.Later && (hit.Value == null || hit.Value.Id == old.SteamId))
            {
                ledger.NotFound(SteamTitle, id, asked);
                return await One(question with { SteamId = old.SteamId }, stop).ConfigureAwait(false);
            }
            if (hit.Value == null) return Missed(hit.Result);
            app = hit.Value.Id;
            // The new title leads to the same game.
            if (old?.SteamId == app) (known, old) = (old, null);
        }
        var answer = await steam.Get(app, stop).ConfigureAwait(false);
        if (answer.Value is not { } item) return Missed(answer.Result);
        if (question.Names is { } names && !names.Any(name => NameKey.Fits(name, item.Name) || StoreTitle.Choose(name, [new(app, item.Name)]) != null || StoreTitle.Completes(name, item.Name)))
        {
            ledger.NotFound(SteamId, id, $"{app}");
            return await One(question with { SteamId = null, Names = null }, stop).ConfigureAwait(false);
        }
        // Found by its name only. Music and extras can have the name of the game.
        if (question.SteamId == null && !item.Game) return Missed(WebResult.NotFound);
        ledger.Found(SteamSource, id);

        bool news = false, waiting = false;
        if (old != null) return await Replace().ConfigureAwait(false);
        if (wantFacts)
        {
            var next = Facts(await steam.Details(app, stop).ConfigureAwait(false));
            waiting = !next.Whole;
            if (next != known)
            {
                facts.Set(id, next);
                Interlocked.Increment(ref found);
                news = true;
            }
        }
        if (wantCover && ledger.Due(SteamCover, id, asked))
        {
            var (state, picture) = await Picture().ConfigureAwait(false);
            // Before remembering: a full disk is not "done".
            if (state == LookupState.Done && folder.Save(id, picture))
            {
                Interlocked.Increment(ref covers);
                if (facts.Of(id) is { } now) Set(now with { Cover = CoverFolder.Mark(picture) });
                news = true;
            }
            if (state == LookupState.Later) waiting = true;
            else Remember(state, SteamCover, id, asked);
        }
        if (waiting) Interlocked.Increment(ref later);
        return news;

        GameFacts Facts(SteamStore.Answer<SteamStore.Page> page)
        {
            // A closed page is an answer too, but it says nothing new. Without any answer the page is asked for again.
            bool whole = page.Result == WebResult.Found, silent = page.Value is null or { Closed: true };
            var before = silent && known?.Language == locale.Language ? known : null;
            return new(app, item.Name, question.SteamId == null ? question.Title : null, locale.Language,
                item.Description ?? page.Value?.Description ?? before?.Description, silent ? before?.Genre : page.Value!.Genre, item.Released, whole)
            {
                Cover = known?.Cover,
                Video = question.SteamId == null ? null : silent ? known?.Video : page.Value!.Video,
                VideoAsked = question.SteamId == null ? null : whole ? today : known?.VideoAsked
            };
        }

        async Task<(LookupState State, byte[] Body)> Picture()
        {
            var picture = item.Cover == null ? WebAnswer.NotFound : await steam.Picture(item.Cover, stop).ConfigureAwait(false);
            return (picture.Result switch { WebResult.Found => LookupState.Done, WebResult.Later => LookupState.Later, _ => LookupState.NotFound }, picture.Body);
        }

        // The cover first and the facts with its checksum right behind it, so that one game never has the text of another.
        async Task<bool> Replace()
        {
            var next = Facts(await steam.Details(app, stop).ConfigureAwait(false));
            if (!next.Whole) return Open();
            var mark = facts.FoundCover(id);
            bool ours = mark != null && folder.Is(id, mark);
            if (ours || wantCover && ledger.Due(SteamCover, id, asked))
            {
                var (state, picture) = await Picture().ConfigureAwait(false);
                if (state == LookupState.Later) return Open();
                if (state == LookupState.Done && folder.Save(id, picture, mark))
                {
                    Interlocked.Increment(ref covers);
                    next = next with { Cover = CoverFolder.Mark(picture) };
                }
                else if (state == LookupState.NotFound && ours)
                {
                    // Only a picture that is wrong for sure goes away without another one.
                    if (Elsewhere()) folder.Forget(id, mark!);
                    else next = next with { Cover = mark };
                }
                Remember(state, SteamCover, id, asked);
            }
            Set(next);
            Interlocked.Increment(ref found);
            return true;
        }

        bool Open()
        {
            Interlocked.Increment(ref later);
            return false;
        }

        // The place for covers of other sources would come first.
        void Set(GameFacts next)
        {
            facts.SetFoundCover(id, null);
            facts.Set(id, next);
        }

        // It was found by its title, and that is another one now. The spelling does not count.
        bool Elsewhere() => old?.Title is { } before && NameKey.Of(NameKey.Short(before)) != NameKey.Of(NameKey.Short(question.Title));

        bool Missed(WebResult result)
        {
            bool gone = result != WebResult.Later && Elsewhere();
            if (gone)
            {
                if (facts.FoundCover(id) is { } mark) folder.Forget(id, mark);
                facts.SetFoundCover(id, null);
                facts.Set(id, null);
            }
            Remember(result == WebResult.Later ? LookupState.Later : LookupState.NotFound, SteamSource, id, asked);
            return gone;
        }
    }

    private void Remember(LookupState state, string source, string id, string question)
    {
        if (state == LookupState.Later) Interlocked.Increment(ref later);
        else if (state == LookupState.NotFound) ledger.NotFound(source, id, question);
        else ledger.Found(source, id);
    }

    // A picture that cannot be written says nothing about the game. When the disk is full, nothing more is downloaded.
    private async Task Guarded(Func<Task> work)
    {
        if (Volatile.Read(ref diskFailures) >= DiskPatience)
        {
            Interlocked.Increment(ref later);
            return;
        }
        try
        {
            await work().ConfigureAwait(false);
        }
        // Costs only this game. The next run asks for it again.
        catch (CoverInUseException) { Interlocked.Increment(ref later); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            disk = $"A cover could not be saved: {error.Message}";
            Interlocked.Increment(ref diskFailures);
            Interlocked.Increment(ref later);
        }
    }

    // As if the disk were full: nothing more is loaded, and everything is asked again by the next run.
    private void Room()
    {
        if (free() >= Space.Least) return;
        disk = Space.Short;
        Volatile.Write(ref diskFailures, DiskPatience);
    }

    private void Save()
    {
        Room();
        lock (saving)
        {
            try
            {
                var saved = notes.KnownTo(facts);
                if (facts.Save()) notes.Done(saved); // Otherwise the covers would count as the player's own after the next start.
                origins.Save();
                ledger.Save();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { disk = $"The search could not be saved: {error.Message}"; }
        }
    }
}
