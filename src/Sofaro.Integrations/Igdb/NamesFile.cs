using System.Collections.Concurrent;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Igdb;

// lookup/names.json in the profile: what the databases said about the name of every game. Everything in it can be found again, so
// a file that cannot be read counts as empty and one that cannot be written is no problem. The answers of the player are not here
// but in the library. Any thread may use it.
public sealed class NamesFile
{
    private const int Format = 1;
    private sealed record Content(int Version, NameFinding?[] Findings);

    private readonly string path;
    private readonly ConcurrentDictionary<ChoiceKey, NameFinding> findings = new();
    private readonly Lock saving = new();
    private readonly bool lost; // It was there and could not be read. The player was told about these games before.
    private volatile bool changed;
    private int version;

    // Another number means that something is new.
    public int Changes => Volatile.Read(ref version);

    public NamesFile(string profile)
    {
        path = Path.Combine(profile, "lookup", "names.json");
        if (CacheFile.Read<Content>(path) is not { Version: Format, Findings: { } all })
        {
            lost = File.Exists(path);
            return;
        }
        foreach (var one in all)
            if (one is { GameId: not null, Source: not null, Title: not null, Near: not null } && one.Near.All(Whole) && (one.Sure == null || Whole(one.Sure))) findings[new(one.GameId, one.Source)] = one;
        static bool Whole(NameHit? hit) => hit is { Id: not null, Name: not null };
    }

    public NameFinding[] All => [.. findings.Values];
    public NameFinding? Of(string gameId, string source) => findings.GetValueOrDefault(new(gameId, source));

    public void Set(NameFinding finding)
    {
        var key = new ChoiceKey(finding.GameId, finding.Source);
        findings[key] = lost && !findings.ContainsKey(key) ? finding with { Told = true } : finding;
        Interlocked.Increment(ref version);
        changed = true;
    }

    // The player was told about these games. That never happens a second time.
    public void Told(IEnumerable<ChoiceKey> keys)
    {
        foreach (var key in keys) Change(key, finding => finding with { Told = true });
    }

    // The search and the screen can change the same one.
    internal void Change(ChoiceKey key, Func<NameFinding, NameFinding> edit)
    {
        while (findings.TryGetValue(key, out var old))
        {
            var next = edit(old);
            if (next == old) return;
            if (!findings.TryUpdate(key, next, old)) continue;
            Interlocked.Increment(ref version);
            changed = true;
            return;
        }
    }

    public void Save()
    {
        lock (saving)
        {
            if (!changed) return;
            changed = false;
            try { CacheFile.Write(path, new Content(Format, [.. findings.Values.OrderBy(one => one.GameId, StringComparer.Ordinal).ThenBy(one => one.Source, StringComparer.Ordinal)])); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { changed = true; }
        }
    }
}
