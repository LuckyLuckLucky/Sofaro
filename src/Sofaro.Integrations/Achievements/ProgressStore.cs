using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Achievements;

// What a service said about one game and one player. Seen is when the progress was there, Asked when anybody asked last: a profile
// that became private keeps its old progress. The icons are addresses here.
internal sealed record KeptProgress(OnlineState State, string Player, DateTimeOffset Asked, DateTimeOffset? Seen, Listed[] List, Earned[] Earned)
{
    public int Version { get; init; } = 1;
    // Only Steam: its list is a question of its own and changes rarely.
    public DateTimeOffset? ListAsked { get; init; }
    public string Language { get; init; } = "";

    internal bool Whole => Version == 1 && Player != null && List?.All(one => one is { Id: not null, Title: not null, Description: not null }) == true && Earned?.All(one => one is { Id: not null }) == true;
}

// The last answer for every game, in lookup/achievements of the profile. It is what is shown without internet.
internal sealed class ProgressStore(TimeProvider clock, string profile)
{
    private readonly Lock sync = new();
    private readonly Dictionary<string, KeptProgress> kept = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Key, string Player), DateTimeOffset> tried = [];

    // Key is "retro:<number>" or "steam:<number>". What belongs to another player counts as nothing.
    internal KeptProgress? Of(string key, string player)
    {
        lock (sync)
        {
            if (!kept.TryGetValue(key, out var one) && CacheFile.Read<KeptProgress>(Place(key)) is { Whole: true } read) kept[key] = one = read;
            return one?.Player == player ? one : null;
        }
    }

    // Whether it may be asked for now. The next ten minutes it may not, whatever comes of it. A game without achievements hardly ever gets some.
    // Played: the game has just ended. The page was often opened right before a short game, and its news would be missing then.
    internal bool Turn(string key, string player, KeptProgress? old, bool played = false)
    {
        var now = clock.GetUtcNow();
        var every = played ? KeyedAnswer.AfterGame : KeyedAnswer.Every;
        lock (sync)
        {
            if (KeyedAnswer.Within(old?.Asked, now, old?.State == OnlineState.None ? TimeSpan.FromDays(7) : every) ||
                tried.TryGetValue((key, player), out var last) && KeyedAnswer.Within(last, now, every)) return false;
            tried[(key, player)] = now;
            return true;
        }
    }

    // The key was not accepted, or a game started in the middle: there is no answer, and it may be tried at once.
    internal void Again(string key, string player) { lock (sync) tried.Remove((key, player)); }

    internal void Set(string key, KeptProgress next)
    {
        lock (sync)
        {
            kept[key] = next;
            try { CacheFile.Write(Place(key), next); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Until Sofaro ends it is used from here.
        }
    }

    private string Place(string key) => Path.Combine(profile, "lookup", "achievements", key.Replace(':', '-') + ".json");
}
