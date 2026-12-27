using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Updates;

/// <summary>What the last search over all games has found, by the id of the game, in lookup/updates-found.json of the profile.</summary>
public sealed record UpdatesFound(DateTimeOffset At, Dictionary<string, GameUpdate> Found)
{
    private static string File(string profile) => Path.Combine(profile, "lookup", "updates-found.json");

    // A file that is damaged or gone counts as never searched.
    public static UpdatesFound Read(string profile) => CacheFile.Read<UpdatesFound>(File(profile)) is { Found: { } found } kept
        ? kept with { Found = new(found.Where(one => one.Value is { Title: not null }), StringComparer.Ordinal) } : new(default, new(StringComparer.Ordinal));

    // What was learned about single games while the search was still going on: it is newer than what the search had seen of them. Null: none any more, or refused.
    public UpdatesFound With(IReadOnlyDictionary<string, GameUpdate?> learned)
    {
        if (learned.Count == 0) return this;
        Dictionary<string, GameUpdate> all = new(Found, StringComparer.Ordinal);
        foreach (var (game, update) in learned)
            if (update == null) all.Remove(game);
            else all[game] = update;
        return this with { Found = all };
    }

    public void Write(string profile)
    {
        try { CacheFile.Write(File(profile), this); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Searched again at the next start.
    }
}
