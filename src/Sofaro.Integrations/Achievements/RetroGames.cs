using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Emulation;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Achievements;

internal sealed record RetroGame(int Id, string Title, string[] Hashes);

// The games of one console that have achievements.
internal sealed class RetroList(RetroGame[] games, DateTimeOffset asked)
{
    private readonly Dictionary<string, int> hashes = Hashes(games);
    // "One Name | Other Name" is one game with two names.
    private readonly ILookup<string, int> titles = games.Where(IsGame).SelectMany(game => game.Title.Split('|').Select(name => (Key: Key(name), game.Id)))
        .Where(pair => pair.Key.Length > 0).Distinct().ToLookup(pair => pair.Key, pair => pair.Id, StringComparer.Ordinal);

    internal DateTimeOffset Asked => asked;
    internal int Count => games.Length;

    internal int? ByHash(string hash) => hashes.TryGetValue(hash, out int id) ? id : null;

    // Only when exactly one game has this name. Two of them would be a guess.
    internal int? ByTitle(string title) => Key(title) is { Length: > 0 } key && titles[key].ToArray() is [var id] ? id : null;

    private static string Key(string title) => NameKey.Of(NameKey.Short(title.Trim()));

    // "~Hack~ Name" is what somebody made from a game, "Name [Subset - Bonus]" are more achievements for the same one.
    private static bool IsGame(RetroGame game) => !game.Title.StartsWith('~') && !IsSubset(game);
    private static bool IsSubset(RetroGame game) => game.Title.Contains("[Subset", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, int> Hashes(RetroGame[] games)
    {
        Dictionary<string, int> all = new(StringComparer.OrdinalIgnoreCase);
        foreach (var game in games.OrderBy(IsSubset)) // The game itself comes first.
            foreach (var hash in game.Hashes) all.TryAdd(hash, game.Id);
        return all;
    }
}

// Settled: the lists and the file are known, so without a number there is none. Uncertain: found by the title only. Away: the file cannot be
// read right now.
internal sealed record RetroMatch(int? Id, bool Uncertain = false, bool Settled = true, bool Away = false)
{
    internal static readonly RetroMatch Open = new(null, Settled: false), None = new((int?)null);
}

// Which game of RetroAchievements a file is. A cartridge is known by its hash, as there. Without one it has no answer: another
// version of a game does not count there either. A disc has a hash too, but not every way of packing one can be read here, so for a disc without one its title has to do.
internal sealed class RetroGames(RetroClient client, TimeProvider clock, string profile)
{
    private const int Version = 1;
    private const int Rules = 1; // One more when a file can get another hash than before. Then all are read again.
    private const long Small = 64L << 20;
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(30);
    private sealed record Content(int Version, DateTimeOffset Asked, RetroGame[] Games);
    private sealed record KeptHash(long Size, DateTime Time, string Console, string? Hash, int Rules = 0, string? Parts = null); // Parts: the tracks and discs that a list names.

    // By our names in emulation.json.
    private static readonly Dictionary<string, int> Discs = new(StringComparer.Ordinal)
    {
        ["Sega Mega-CD"] = 9, ["Sony PlayStation"] = 12, ["Nintendo GameCube"] = 16, ["Nintendo Wii"] = 19, ["Sony PlayStation 2"] = 21, ["Sega Saturn"] = 39, ["Sega Dreamcast"] = 40,
        ["Sony PSP"] = 41, ["Panasonic 3DO"] = 43, ["SNK Neo Geo CD"] = 56
    };

    // Cards and discs of the PC Engine are one console here and two there. The file says which.
    private static int? Disc(string console, string? rom) => Discs.TryGetValue(console, out int number) ? number
        : console == "NEC PC Engine" && Path.GetExtension(rom)?.ToLowerInvariant() is ".cue" or ".ccd" or ".chd" or ".toc" or ".m3u" ? 76 : null;

    // Consoles there whose games are often taken for each other: disks of the Famicom Disk System and cartridges of the NES, games of
    // the DSi beside those of the DS, and Game Boy and Game Boy Color in each other's. What is in neither list has no achievements.
    private static int[] Numbers(int number, string rom) => (number, Path.GetExtension(rom).ToLowerInvariant()) switch
    {
        (7, ".fds") => [81, 7],
        (81, _) => [81, 7],
        (7, _) => [7, 81],
        (4, _) => [4, 6],
        (6, _) => [6, 4],
        (18, ".dsi" or ".ids") => [78, 18],
        (18, _) => [18, 78],
        _ => [number]
    };

    private readonly string folder = Path.Combine(profile, "lookup", "retro");
    private readonly Lock sync = new();
    private readonly Dictionary<int, RetroList> lists = [];
    private readonly Dictionary<int, DateTimeOffset> tried = [];
    private Dictionary<string, KeptHash>? hashes;

    internal static bool Knows(string? console) => console != null && (Discs.ContainsKey(console) || RomHash.Console(console) != null);

    // Without ask only what is known here: nothing is loaded and no file is read. Large: a file over 64 MB may be read too.
    internal async Task<RetroMatch> Find(string console, string? rom, string title, bool ask, bool large, CancellationToken stop)
    {
        if (rom != null) rom = UnpackedGames.File(rom);
        var disc = Disc(console, rom);
        if ((disc ?? RomHash.Console(console)) is not { } number) return RetroMatch.None;
        if (disc != null)
        {
            if (await List(number, ask, stop).ConfigureAwait(false) is not { } discs) return RetroMatch.Open;
            // Of a disc only a few pieces are read, however large it is.
            if (!string.IsNullOrEmpty(rom) && Hash(rom, console, ask, true, stop, disc).Hash is { } own && discs.ByHash(own) is { } sure) return new(sure);
            return discs.ByTitle(title) is { } found ? new(found, Uncertain: true) : RetroMatch.None;
        }
        if (string.IsNullOrEmpty(rom)) return RetroMatch.None;
        (bool Known, string? Hash, bool Away)? file = null;
        foreach (int one in Numbers(number, rom))
        {
            // The file is read only when there is a list to look into.
            if (await List(one, ask, stop).ConfigureAwait(false) is not { } list) return RetroMatch.Open;
            var (known, hash, away) = file ??= Hash(rom, console, ask, large, stop);
            if (!known) return RetroMatch.Open with { Away = away };
            if (hash == null) return RetroMatch.None;
            if (list.ByHash(hash) is { } id) return new(id);
        }
        return RetroMatch.None;
    }

    // Every file is read at most once. A new size or time is another file.
    private (bool Known, string? Hash, bool Away) Hash(string rom, string console, bool read, bool large, CancellationToken stop, int? disc = null)
    {
        try
        {
            if (disc == null && RomHash.OnlyName(console)) return (true, RomHash.Of(rom, console, stop), false);
            var info = new FileInfo(rom);
            if (!info.Exists) return (false, null, true);
            var now = new KeptHash(info.Length, info.LastWriteTimeUtc, console, null, Rules, disc == null ? null : GameParts.Stamp(rom));
            lock (sync)
            {
                hashes ??= CacheFile.Read<Dictionary<string, KeptHash>>(Place("files")) ?? [];
                if (hashes.TryGetValue(rom, out var kept) && kept != null && kept with { Hash = null } == now) return (true, kept.Hash, false);
            }
            if (!read || info.Length > Small && !large) return default;
            if (GameParts.IsInCloud(info)) return (false, null, true); // Reading it would load all of it.
            try { now = now with { Hash = disc is { } number ? DiscHash.Of(rom, number, stop) : RomHash.Of(rom, console, stop) }; }
            catch (InvalidDataException) { } // A damaged file. It stays so until it changes.
            lock (sync)
            {
                hashes![rom] = now;
                Save("files", hashes);
            }
            return (true, now.Hash, false);
        }
        // The drive is gone, or the file is in use. Next time.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return (false, null, true); }
    }

    // Null when there is none and it cannot be loaded now. An old one is better than nothing.
    private async Task<RetroList?> List(int console, bool ask, CancellationToken stop)
    {
        RetroList? known;
        lock (sync)
        {
            if (!lists.TryGetValue(console, out known) && CacheFile.Read<Content>(Place($"{console}")) is { Version: Version, Games: not null } read && read.Games.All(Whole))
                lists[console] = known = new(read.Games, read.Asked);
            var now = clock.GetUtcNow();
            if (!ask || known != null && KeyedAnswer.Within(known.Asked, now, Fresh) ||
                tried.TryGetValue(console, out var last) && KeyedAnswer.Within(last, now, KeyedAnswer.Every)) return known;
            tried[console] = now;
        }
        WebResult result;
        RetroGame[]? games;
        try { (result, games) = await client.Ask("API_GetGameList", $"i={console}&h=1&f=1", Read, stop).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // A game started in the middle. There is no answer, so it is tried again next time.
            lock (sync) tried.Remove(console);
            throw;
        }
        // Another key is tried at once.
        if (result == WebResult.Denied) lock (sync) tried.Remove(console);
        // Every console has games. A list that lost most of them is a mistake.
        if (games is not { Length: > 0 } || games.Length < known?.Count / 2) return known;
        var next = new RetroList(games, clock.GetUtcNow());
        lock (sync)
        {
            lists[console] = next;
            Save($"{console}", new Content(Version, next.Asked, games));
        }
        return next;
        static bool Whole(RetroGame? game) => game is { Title: not null, Hashes: not null } && !game.Hashes.Contains(null);
    }

    private static RetroGame[]? Read(JsonElement root) => root.ValueKind != JsonValueKind.Array ? null
        : [.. from one in root.EnumerateArray()
              let id = one.Whole("ID")
              let title = one.Text("Title")
              where id is > 0 and <= int.MaxValue && title is { Length: > 0 }
              select new RetroGame((int)id, title, [.. one.List("Hashes").Where(hash => hash.ValueKind == JsonValueKind.String).Select(hash => hash.GetString()!)])];

    private string Place(string name) => Path.Combine(folder, name + ".json");

    private void Save<T>(string name, T content)
    {
        try { CacheFile.Write(Place(name), content); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Until Sofaro ends it is used from here.
    }
}
