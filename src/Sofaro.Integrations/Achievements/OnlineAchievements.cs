using System.Collections.Concurrent;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Achievements;

// A game started through Steam has its SteamId. An old one has a Console, by its name in emulation.json, and its File, for an archive
// the archive. MayAsk is the setting MayAskAchievements. Opened: the player opened the page or the list of this game, moving over it
// is not enough. JustPlayed: it was played and has ended. Language is Steam's name of it.
public sealed record OnlineQuestion(string Title, string? Console = null, string? File = null, string? SteamId = null, bool MayAsk = false, bool Opened = false, bool JustPlayed = false, string Language = "english");

// Seen is when the service said it: show it with its day when that is not now. Uncertain: found by the title only, it could be another
// game of the same name. Problem says in plain words why there is nothing newer, never with a key or a name.
public sealed record OnlineAnswer(OnlineState State, GameAchievements? Achievements = null, DateTimeOffset? Seen = null, bool Uncertain = false, string? Problem = null)
{
    // Where the picture of each achievement can be loaded, by its id. Achievement.Icon is always a file.
    internal IReadOnlyDictionary<string, string> Pictures { get; init; } = new Dictionary<string, string>();
}

/// <summary>Achievements from Steam and RetroAchievements, with a key of the player. One for the whole program, from any thread.
/// It never throws for the network or the disk, only when it is stopped.</summary>
/// <remarks>How the shell calls it:
/// 1. Look with MayAsk = false: what is kept, in some milliseconds. Show it.
/// 2. Look with MayAsk = settings.MayAskAchievements and Opened or JustPlayed: the same question, now it may load. It can take a
///    minute, and it asks for one game at most every ten minutes, after a game every minute, so it may be called as often as wanted.
/// 3. LoadPictures with that answer, only while the list is on the screen. Each picture is reported when it is there.
/// Never call 2 or 3 while a game runs, and stop them when one starts: a file is read whole and the internet is used.
/// For "2 new achievements" after a game: AchievementNews.Unlocked(before, answer.Achievements), and Baseline for the next time.</remarks>
public sealed class OnlineAchievements
{
    private const string Closed = "Steam does not show your progress. In your Steam profile, set the game details to public.";

    private readonly TimeProvider clock;
    private readonly RetroClient client;
    private readonly RetroGames games;
    private readonly RetroProgress retro;
    private readonly SteamProgress steam;
    private readonly AchievementPictures pictures;
    // One service that takes its time does not hold up the other.
    private readonly SemaphoreSlim retroTurn = new(1), steamTurn = new(1);

    public OnlineAchievements(HttpClient http, TimeProvider clock, ISecretStore secrets, string profile, Func<long>? free = null)
    {
        this.clock = clock;
        var store = new ProgressStore(clock, profile);
        client = new(http, clock, secrets, profile);
        games = new(client, clock, profile);
        retro = new(client, store, clock);
        steam = new(http, store, clock, secrets);
        pictures = new(http, clock, profile, free ?? (() => Space.Free(profile)));
    }

    // Reads the keys, so not on the main thread.
    public bool HasKey => client.HasKey || steam.HasKey;

    public Task<OnlineAnswer> Look(OnlineQuestion question, CancellationToken stop) => Task.Run(async () =>
    {
        bool ask = question.MayAsk && (question.Opened || question.JustPlayed);
        if (question.SteamId is { } app)
        {
            if (app.Length is 0 or > 10 || !app.All(char.IsAsciiDigit)) return new(OnlineState.None);
            if (!steam.HasKey || steam.Player is not { } player) return new(OnlineState.NoKey);
            // What is kept is there at once, also while something else is being loaded.
            if (ask) await steamTurn.WaitAsync(stop).ConfigureAwait(false);
            try { return Answer($"steam:{app}", await steam.Get(app, player, question.Language, ask, stop, question.JustPlayed).ConfigureAwait(false), false, ask ? steam.Problem : null); }
            finally { if (ask) steamTurn.Release(); }
        }
        if (!RetroGames.Knows(question.Console)) return new(OnlineState.None);
        if (!client.HasKey || client.Player is not { } name) return new OnlineAnswer(OnlineState.NoKey);
        if (ask) await retroTurn.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            var match = await games.Find(question.Console!, question.File, question.Title, ask, question.Opened, stop).ConfigureAwait(false);
            if (match.Id is not { } id) return new(match.Settled ? OnlineState.None : OnlineState.Unknown, Problem: match.Settled || !ask ? null : match.Away ? "The file of the game cannot be read right now" : client.Problem);
            return Answer($"retro:{id}", await retro.Get(id, name, ask, stop, question.JustPlayed).ConfigureAwait(false), match.Uncertain, ask ? client.Problem : null);
        }
        finally { if (ask) retroTurn.Release(); }
    }, stop);

    // The same answer with every picture that could be loaded. Arrived gets the id of an achievement and its file, on any thread. First: the ids
    // that are on the screen right now.
    public Task<OnlineAnswer> LoadPictures(OnlineAnswer answer, bool mayAsk, Action<string, string>? arrived, CancellationToken stop, Func<IEnumerable<string>>? first = null) => Task.Run(async () =>
    {
        if (!mayAsk || answer.Achievements is not { } all) return answer;
        var missing = all.List.Where(one => one.Icon == null && answer.Pictures.ContainsKey(one.Id)).ToLookup(one => answer.Pictures[one.Id], one => one.Id, StringComparer.Ordinal);
        if (missing.Count == 0) return answer;
        ConcurrentDictionary<string, string> files = new(StringComparer.Ordinal);
        await pictures.Load(all.Key, missing.Select(ids => ids.Key), (address, file) =>
        {
            foreach (var id in missing[address])
            {
                files[id] = file;
                arrived?.Invoke(id, file);
            }
        }, stop, first == null ? null : () => first().Select(answer.Pictures.GetValueOrDefault).OfType<string>()).ConfigureAwait(false);
        return answer with { Achievements = all with { List = [.. all.List.Select(one => files.TryGetValue(one.Id, out var file) ? one with { Icon = file } : one)] } };
    }, stop);

    // With the pictures that were loaded before.
    internal GameAchievements WithKept(GameAchievements all, IReadOnlyDictionary<string, string> addresses)
    {
        var here = pictures.Here(all.Key);
        return here.Count == 0 ? all
            : all with { List = [.. all.List.Select(one => one.Icon == null && addresses.GetValueOrDefault(one.Id) is { } address && here.TryGetValue(AchievementPictures.Name(address), out var file) ? one with { Icon = file } : one)] };
    }

    private OnlineAnswer Answer(string key, KeptProgress? kept, bool uncertain, string? problem)
    {
        // Trouble of an hour ago says nothing about an answer of now.
        if (KeyedAnswer.Within(kept?.Asked, clock.GetUtcNow(), KeyedAnswer.Every)) problem = null;
        if (kept == null) return new(OnlineState.Unknown, Uncertain: uncertain, Problem: problem);
        if (kept.State == OnlineState.None) return new(OnlineState.None, Seen: kept.Seen, Problem: problem);
        // Without anything seen before, "none found yet" would be a guess.
        var state = kept.Seen == null ? ProgressState.Unreadable : kept.Earned.Any(one => one.Unlocked) ? ProgressState.Read : ProgressState.None;
        var all = LocalAchievements.Join(key, kept.List, kept.Earned, state, kept.State == OnlineState.Private ? [Closed] : []);
        Dictionary<string, string> addresses = new(StringComparer.OrdinalIgnoreCase);
        foreach (var one in all.List)
            if (one.Icon != null) addresses.TryAdd(one.Id, one.Icon);
        all = WithKept(all with { List = [.. all.List.Select(one => one with { Icon = null })] }, addresses);
        return new(kept.State, all, kept.Seen, uncertain, problem) { Pictures = addresses };
    }
}
