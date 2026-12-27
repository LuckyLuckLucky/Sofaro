namespace Sofaro.Shell;

internal sealed class Slide
{
    private float elapsed = Look.MotionSeconds;

    internal bool Active => elapsed < Look.MotionSeconds;

    internal void Begin(bool animate) => elapsed = animate ? 0 : Look.MotionSeconds;

    internal void Tick(float delta, bool suspend, Action<float> move)
    {
        if (elapsed >= Look.MotionSeconds) return;
        elapsed = suspend ? Look.MotionSeconds : Math.Min(Look.MotionSeconds, elapsed + delta);
        float t = elapsed / Look.MotionSeconds;
        move(t * t * (3 - 2 * t));
    }
}

internal static class ShelfWindow
{
    internal static int Slot(int index) => index % Look.ShelfCases;

    internal static IEnumerable<int> Visible(int selected, int count, int margin = 0)
    {
        int first = Math.Max(0, selected - Look.ShelfLeft - margin);
        int end = Math.Min(count, selected - Look.ShelfLeft + Look.ShelfCases + margin);
        return Enumerable.Range(first, end - first);
    }
}

// Placeholders are borrowed from a fixed pool. Only decoded covers belong to the cache.
internal sealed class CoverCache<T>(Func<string, T> placeholder, Action<T> release, long budget = long.MaxValue)
{
    private readonly Dictionary<string, (T Cover, long Size, long Used)> decoded = [];
    private readonly HashSet<string> requested = [];
    private readonly List<string> pending = [];
    private string? loading;
    private readonly Dictionary<string, long> deferred = [];
    private HashSet<string> visible = [];
    private long clock;
    internal long Bytes { get; private set; }

    internal void PlanShelf(int selected, int count, Func<int, string> id)
    {
        var pinned = ShelfWindow.Visible(selected, count).Select(id).ToHashSet();
        var range = ShelfWindow.Visible(selected, count, Look.ShelfMargin);
        Keep(range.Select(id).ToHashSet(), pinned);
        // Load pushes onto a stack. Rebuild priority even for overlapping windows.
        foreach (int i in range.OrderByDescending(i => Math.Abs(i - selected)))
        {
            string key = id(i);
            if (!decoded.ContainsKey(key)) Load(key);
        }
    }

    internal bool MakeRoom(long size)
    {
        while (Bytes + size > budget)
        {
            string? oldest = decoded.Keys.Where(id => !visible.Contains(id))
                .MinBy(id => decoded[id].Used);
            if (oldest == null)
            {
                if (loading != null) deferred[loading] = size;
                return false;
            }
            Remove(oldest);
            requested.Remove(oldest);
            pending.Remove(oldest);
        }
        return true;
    }

    private void Remove(string id)
    {
        if (!decoded.Remove(id, out var item)) return;
        Bytes -= item.Size;
        release(item.Cover);
    }

    internal T Load(string id)
    {
        if (decoded.TryGetValue(id, out var item))
        {
            decoded[id] = (item.Cover, item.Size, ++clock);
            return item.Cover;
        }
        // Reprioritize visible requests without retrying missing files on every key.
        if (requested.Add(id) || pending.Remove(id)) pending.Add(id);
        return placeholder(id);
    }

    // A file came that was missing before. Without this it would show only after the game left the window.
    // Again: there is a new one, also for a game that shows one. That one stays until the new one is read.
    internal void Retry(string id, bool again = false)
    {
        if (requested.Contains(id) && (again || !decoded.ContainsKey(id)) && !deferred.ContainsKey(id) && loading != id && !pending.Contains(id)) pending.Add(id);
    }

    // Its file is another one now, or gone. The old picture goes at once, also one that is being read, so select or bind anew afterwards.
    internal void Forget(string id)
    {
        Remove(id);
        deferred.Remove(id);
        if (loading == id) loading = null;
        if (requested.Contains(id) && !pending.Contains(id)) pending.Add(id);
    }

    // Games were joined or taken apart. A picture that does not belong to its game any more goes at once, so select anew
    // afterwards. Null: it belongs there, but a better one can be there now. It stays until that is read.
    // What is missing can be there now, also what is being read. All this comes after what the player waits for.
    internal void Renew(Func<string, T, bool?> belongs)
    {
        foreach (var id in requested)
        {
            bool? stays = decoded.TryGetValue(id, out var item) ? belongs(id, item.Cover) : deferred.ContainsKey(id);
            if (stays == true) continue;
            if (stays == false)
            {
                Remove(id);
                deferred.Remove(id);
            }
            if (!pending.Contains(id)) pending.Insert(0, id);
        }
    }

    internal void Pause(string? selected)
    {
        HashSet<string> retained = selected == null ? [] : [selected];
        Keep(retained, retained);
    }

    internal void Keep(HashSet<string> window, HashSet<string>? pinned = null)
    {
        visible = pinned ?? [];
        if (loading != null && !window.Contains(loading)) loading = null;
        pending.RemoveAll(id => !window.Contains(id));
        requested.RemoveWhere(id =>
        {
            if (window.Contains(id)) return false;
            deferred.Remove(id);
            Remove(id);
            return true;
        });
        // Only a window change can release pinned bytes. Requeue here so
        // PlanShelf can still sort retries alongside the new requests.
        if (deferred.Count > 0)
        {
            long available = budget - decoded.Where(pair => visible.Contains(pair.Key)).Sum(pair => pair.Value.Size);
            foreach (var (id, size) in deferred)
            {
                if (size > available) continue;
                deferred.Remove(id);
                pending.Add(id);
            }
        }
    }

    internal string? Start()
    {
        if (pending.Count == 0) return null;
        loading = pending[^1];
        pending.RemoveAt(pending.Count - 1);
        return loading;
    }

    internal string? Finish(long size = 0)
    {
        var id = loading != null && MakeRoom(size) ? loading : null;
        loading = null;
        return id;
    }

    internal void Replace(string id, T cover, long size = 0)
    {
        Remove(id);
        requested.Add(id); // It can have made room for its own new cover.
        decoded.Add(id, (cover, size, ++clock));
        Bytes += size;
    }
}
