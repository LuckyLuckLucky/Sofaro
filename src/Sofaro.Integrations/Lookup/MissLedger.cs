using System.Text.Json;
using Sofaro.Core;

namespace Sofaro.Integrations.Lookup;

// Remembers what was asked and not found, so a source is not asked the same at every start: again after 7 days, then
// after 30. A question that changed, for example after a renaming, is asked at once. Losing the file costs only requests.
internal sealed class MissLedger
{
    private const int Version = 1;
    internal sealed record Miss(string Source, string Id, string Question, DateTimeOffset Last, int Count);
    private sealed record Content(int Version, Miss[] Misses);

    private readonly string path;
    private readonly TimeProvider clock;
    private readonly Lock sync = new();
    private readonly Dictionary<(string Source, string Id), Miss> misses = [];
    private bool changed;

    internal MissLedger(string path, TimeProvider clock)
    {
        this.path = path;
        this.clock = clock;
        if (CacheFile.Read<Content>(path) is { Version: Version, Misses: { } known })
            foreach (var miss in known)
                if (miss is { Source: not null, Id: not null, Question: not null }) misses[(miss.Source, miss.Id)] = miss;
    }

    internal bool Due(string source, string id, string question)
    {
        lock (sync)
        {
            if (!misses.TryGetValue((source, id), out var miss) || miss.Question != question) return true;
            var passed = clock.GetUtcNow() - miss.Last;
            // Before the last question: the clock of the PC was wrong then or is now.
            return passed < TimeSpan.Zero || passed >= TimeSpan.FromDays(miss.Count <= 1 ? 7 : 30);
        }
    }

    internal void NotFound(string source, string id, string question)
    {
        lock (sync)
        {
            int before = misses.TryGetValue((source, id), out var miss) && miss.Question == question ? miss.Count : 0;
            misses[(source, id)] = new(source, id, question, clock.GetUtcNow(), before + 1);
            changed = true;
        }
    }

    internal void Found(string source, string id)
    {
        lock (sync) changed |= misses.Remove((source, id));
    }

    internal void Save()
    {
        lock (sync)
        {
            if (!changed) return;
            CacheFile.Write(path, new Content(Version, [.. misses.Values]));
            changed = false;
        }
    }
}
