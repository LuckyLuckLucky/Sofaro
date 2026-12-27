using System.Collections.Concurrent;
using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Covers;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Facts;

// What a store says about a game. Title is what was asked, or null when the store id was known.
// Whole is false while the genre is still missing because its source did not answer.
public sealed record GameFacts(uint SteamId, string Name, string? Title, string Language, string? Description, string? Genre,
    DateOnly? Released, bool Whole)
{
    // The picture that was found together with these facts, by its checksum. Only that one may be replaced later.
    public string? Cover { get; init; }

    // The list of a trailer at Steam, and when it was asked for. Only for a game whose store id is certain.
    public string? Video { get; init; }
    public DateOnly? VideoAsked { get; init; }
}

// game-facts.json in the profile, by the id of the game. Every source has its own place, and what the player sees is chosen
// while reading. So no source overwrites another, and nothing the player set is ever touched.
// It is more than a cache: the texts of Playnite are gone for good when Playnite is. Any thread may use it.
public sealed class FactsFile
{
    // 2: the trailers. A Sofaro that does not know them must not write the file without them.
    private const int Version = 2;
    private const int Tries = 10;
    private const string Wanted = "english"; // The language of Sofaro so far.

    // Cover: the checksum of a picture Sofaro found itself, apart from the store's.
    // Doubted: the checksum of a cover of Playnite whose entry there is most likely another game.
    // Trailer: a video file of Playnite. It stays where it is and is only read. Clip: the same, made by Lumen out of pictures.
    private sealed record Entry(GameFacts? Steam = null, GameText? Playnite = null, string? Cover = null, string? Trailer = null, IgdbFacts? Igdb = null, PictureNames? Pictures = null, string? Clip = null, string? Logo = null, string? Art = null, string? Doubted = null)
    {
        internal bool IsEmpty => this is { Steam: null, Playnite: null, Cover: null, Trailer: null, Igdb: null, Pictures: null, Clip: null, Logo: null, Art: null, Doubted: null };
    }
    private sealed record Content(int Version, Dictionary<string, Entry?> Games);

    private readonly string path;
    private readonly ConcurrentDictionary<string, Entry> games = new(StringComparer.Ordinal);
    private readonly Lock saving = new();
    private volatile bool saves = true;
    private volatile bool changed;

    private volatile bool missed; // The file is there, and nobody could read it yet.
    private readonly Action pause;

    // Later: the start does not wait for some megabytes of text. Load has to come before anything is set or saved.
    // Pause is what happens between two tries to read a locked file. Only tests need another one.
    public FactsFile(string profile, bool later = false, Action? pause = null)
    {
        path = Path.Combine(profile, "game-facts.json");
        this.pause = pause ?? (() => Thread.Sleep(50));
        if (!later) Load();
    }

    // A virus scanner or a backup lets go after a moment.
    public void Load()
    {
        lock (saving)
        {
            missed = !Take();
            for (int left = Tries; missed && left > 1; left--)
            {
                pause();
                missed = !Take();
            }
        }
    }

    // False: locked. That says nothing about its content, so nothing is written over it, and the next save tries again.
    private bool Take()
    {
        byte[] data;
        try { data = File.ReadAllBytes(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        try
        {
            if (VersionOf(data) > Version)
            {
                saves = false; // Of a newer Sofaro.
                return true;
            }
            var read = JsonSerializer.Deserialize<Content>(data)?.Games ?? throw new JsonException("No games");
            foreach (var (id, entry) in read)
                if (entry != null) games.AddOrUpdate(id, Sound(entry), (_, newer) => Fill(newer, Sound(entry)));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            try { File.Move(path, Path.Combine(Path.GetDirectoryName(path)!, $"game-facts.damaged-{Guid.NewGuid():N}.json")); }
            catch (Exception other) when (other is IOException or UnauthorizedAccessException) { saves = false; }
        }
        return true;
    }

    // Without what a hand or another program broke.
    private static Entry Sound(Entry entry) => entry with { Steam = entry.Steam is { Name: not null, Language: not null } ? entry.Steam : null, Playnite = entry.Playnite is { Language: not null } ? entry.Playnite : null,
        Igdb = entry.Igdb is { Asked: not null, Text.Language: not null } ? entry.Igdb : null,
        Pictures = entry.Pictures is { Asked: not null, Collection: not null, Names: not null } ? entry.Pictures : null };

    // What was learned while the file was locked is newer. Everything else in it stays.
    private static Entry Fill(Entry newer, Entry old) => new(newer.Steam ?? old.Steam, newer.Playnite ?? old.Playnite, newer.Cover ?? old.Cover,
        newer.Trailer ?? old.Trailer, newer.Igdb ?? old.Igdb, newer.Pictures ?? old.Pictures, newer.Clip ?? old.Clip, newer.Logo ?? old.Logo, newer.Art ?? old.Art,
        newer.Cover == null ? newer.Doubted ?? old.Doubted : null);

    // It is written first, so a newer file is recognised even if nothing else in it can be read.
    private static int VersionOf(byte[] data)
    {
        var reader = new Utf8JsonReader(data);
        return reader.Read() && reader.TokenType == JsonTokenType.StartObject && reader.Read() && reader.ValueTextEquals("Version"u8) && reader.Read()
            ? reader.GetInt32() : throw new JsonException("No version");
    }

    public GameFacts? Of(string id) => games.GetValueOrDefault(id)?.Steam;

    // The checksum of the cover Sofaro found itself. The player's own has none.
    public string? FoundCover(string id) => games.GetValueOrDefault(id) is { } entry ? entry.Cover ?? entry.Steam?.Cover : null;

    // Playnite names a game that is younger than the console, so its cover is most likely that of the other game too.
    internal bool Doubts(string id) => games.GetValueOrDefault(id)?.Playnite?.Doubtful == true;

    // The checksum of such a cover. It is shown until the right one is found.
    internal string? DoubtedCover(string id) => games.GetValueOrDefault(id) is { Playnite.Doubtful: true } entry ? entry.Doubted : null;
    internal void SetDoubtedCover(string id, string mark) => Change(id, entry => entry with { Doubted = mark });

    // Whose cover is shown first: the game itself, then those that were joined into it, and of these the ones Sofaro found last.
    public string[] CoverOrder(IEnumerable<string> ids) => [.. ids.Select((id, at) => (Id: id, Last: at > 0 && FoundCover(id) != null)).OrderBy(one => one.Last).Select(one => one.Id)];

    // Ids: the game itself first, then those that were joined into it. Null when nobody says anything.
    public GameText? Shown(params IEnumerable<string> ids)
    {
        List<GameText> all = [];
        foreach (var id in ids)
        {
            if (!games.TryGetValue(id, out var entry)) continue;
            var store = entry.Steam is { } s ? new GameText(s.Language, s.Description, null, s.Genre, s.Released?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) : null;
            var database = entry.Igdb?.Text is { Description: null, Genre: null, Released: null } ? null : entry.Igdb?.Text;
            // With its id the store is certain. Found by title, the entry the player had comes first.
            all.AddRange((entry.Steam?.Title == null ? new[] { store, entry.Playnite, database } : [entry.Playnite, database, store]).OfType<GameText>());
        }
        if (all.Count == 0) return null;
        // The sort keeps the order of equals.
        GameText[] best = [.. all.OrderBy(text => text.Doubtful).ThenBy(text => text.Language != Wanted)];
        var words = best.FirstOrDefault(text => text.Description != null);
        return new(words?.Language ?? best[0].Language, words?.Description, words?.Credit, best.FirstOrDefault(text => text.Genre != null)?.Genre,
            all.FirstOrDefault(text => text.Released != null && !text.Doubtful)?.Released, words?.Doubtful == true);
    }

    // A folder cannot have ":" or "?" in its name, and some are written as one word. The store knows better, but not better than the player.
    public Game Spell(Game game) => game.Title is { } title && Of(game.Id) is { } known && StoreTitle.Spelling(title, known) is { } better ? game with { Title = better } : game;

    // Only what is empty is filled in.
    public Game Fill(Game game, params IEnumerable<string> joined) =>
        string.IsNullOrWhiteSpace(game.Genre) && Shown(joined.Prepend(game.Id))?.Genre is { } genre ? game with { Genre = genre } : game;

    internal void Set(string id, GameFacts? facts) => Change(id, entry => entry with { Steam = facts });

    public void SetPlaynite(string id, GameText text) => Change(id, entry => entry with { Playnite = text });

    internal PictureNames? PicturesOf(string id) => games.GetValueOrDefault(id)?.Pictures;
    internal void SetPictures(string id, PictureNames names) => Change(id, entry => entry with { Pictures = names });

    // The same ids as for Shown.
    public PictureNames? Pictures(DateOnly today, params IEnumerable<string> ids) => ids.Select(id => games.GetValueOrDefault(id)?.Pictures).FirstOrDefault(names => names?.Known(today) == true);

    // It was looked for and there is none.
    public void NoPictures(DateOnly today, params IEnumerable<string> ids)
    {
        foreach (var id in ids)
            if (games.GetValueOrDefault(id)?.Pictures is { Names.Length: > 0 }) Change(id, entry => entry.Pictures == null ? entry : entry with { Pictures = entry.Pictures with { None = today } });
    }

    // An id of YouTube. One that was refused is tried again after a month.
    public string? YouTube(DateOnly today, params IEnumerable<string> ids) => ids.Select(id => games.GetValueOrDefault(id)?.Igdb)
        .FirstOrDefault(facts => WebTrailer.IsId(facts?.Video) && !(facts!.Refused is { } day && Math.Abs(today.DayNumber - day.DayNumber) < 30))?.Video;

    public void RefuseYouTube(DateOnly today, string video, params IEnumerable<string> ids)
    {
        foreach (var id in ids)
            if (games.GetValueOrDefault(id)?.Igdb?.Video == video) Change(id, entry => entry.Igdb == null ? entry : entry with { Igdb = entry.Igdb with { Refused = today } });
    }

    internal IgdbFacts? Igdb(string id) => games.GetValueOrDefault(id)?.Igdb;
    public int? IgdbNumber(string id) => Igdb(id)?.Id;
    internal void SetIgdb(string id, IgdbFacts? facts) => Change(id, entry => entry with { Igdb = facts });

    // From which age the game is. Null: nobody has rated it, as far as is known.
    public int? Age(params IEnumerable<string> ids) => AgeRating.Highest(ids.Select(id => AgeRating.Of(games.GetValueOrDefault(id)?.Igdb?.Ages)));

    // How long a game takes, in minutes. The same ids as for Shown.
    public (int? Main, int? Everything) Length(params IEnumerable<string> ids) =>
        ids.Select(id => games.GetValueOrDefault(id)?.Igdb).FirstOrDefault(facts => facts is { Main: not null } or { Everything: not null }) is { } known ? (known.Main, known.Everything) : default;

    public void SetTrailer(string id, string? file) => Change(id, entry => entry with { Trailer = file });

    // Its number in the store of Steam, when that is known.
    public uint? SteamNumber(params IEnumerable<string> ids) => ids.Select(id => games.GetValueOrDefault(id)?.Steam?.SteamId).FirstOrDefault(number => number is > 0);

    // A large picture of the game, the background in Playnite. Read there and never copied.
    public void SetArt(string id, string? file) => Change(id, entry => entry with { Art = file });
    public string? Art(params IEnumerable<string> ids) => ids.Select(id => games.GetValueOrDefault(id)?.Art).FirstOrDefault(file => file != null);

    // The picture with the name of the game. Also a file of Playnite that is only read. Whether it is there says the one who opens it.
    public void SetLogo(string id, string? file) => Change(id, entry => entry with { Logo = file });

    // Imported before Sofaro knew logos: Playnite keeps the logo of a game beside its trailer.
    public string? Logo(params IEnumerable<string> ids)
    {
        var known = ids.Select(id => games.GetValueOrDefault(id)).OfType<Entry>().ToArray();
        return known.Select(entry => entry.Logo).FirstOrDefault(file => file != null) ??
            known.Select(entry => entry.Trailer ?? entry.Clip).OfType<string>().Where(file => file.Contains(@"\ExtraMetadata\games\", StringComparison.OrdinalIgnoreCase)).Select(file => Path.Combine(Path.GetDirectoryName(file)!, "Logo.png")).FirstOrDefault();
    }

    public void SetClip(string id, string? file) => Change(id, entry => entry with { Clip = file });
    public string? Clip(params IEnumerable<string> ids) => ids.Select(id => games.GetValueOrDefault(id)?.Clip).FirstOrDefault(file => file != null);

    // The same ids as for Shown.
    public string? Trailer(params IEnumerable<string> ids) => ids.Select(id => games.GetValueOrDefault(id)?.Trailer).FirstOrDefault(file => file != null);

    // Never one of a game that was only found by its title.
    public string? SteamTrailer(params IEnumerable<string> ids) =>
        ids.Select(id => games.GetValueOrDefault(id)?.Steam).FirstOrDefault(steam => steam is { Title: null, Video: { } video } && Trailers.SteamTrailer.Knows(video))?.Video;

    // Null: the cover there now is one the player had.
    internal void SetFoundCover(string id, string? mark) =>
        Change(id, entry => entry with { Cover = mark, Doubted = null, Steam = mark == null && entry.Steam?.Cover != null ? entry.Steam with { Cover = null } : entry.Steam });

    private void Change(string id, Func<Entry, Entry> edit)
    {
        while (true)
        {
            var old = games.GetValueOrDefault(id);
            var next = edit(old ?? new());
            if (next == (old ?? new())) return;
            if (old == null ? games.TryAdd(id, next) : games.TryUpdate(id, next, old)) break;
        }
        changed = true;
    }

    // The lookup and an import can both save. True: everything is on the disk, also when there was nothing new to write.
    // False: the file is locked or belongs to a newer Sofaro.
    public bool Save()
    {
        if (!saves) return false;
        lock (saving)
        {
            if (missed && (missed = !Take()) || !saves) return false;
            if (!changed) return true;
            changed = false;
            try { CacheFile.Write(path, new Content(Version, games.Where(pair => !pair.Value.IsEmpty).ToDictionary(pair => pair.Key, Entry? (pair) => pair.Value))); }
            catch
            {
                changed = true;
                throw;
            }
            return true;
        }
    }
}
