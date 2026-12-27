namespace Sofaro.Integrations.Watch;

/// <summary>Decides when a source of games searches again. Only times and numbers, used by one thread at a time. A search is cheap, so nothing
/// is ever judged by looking at a single folder: whatever happens makes its source due, and only the search says what is there.</summary>
public sealed class SearchTurns(int quiet = SearchTurns.Quiet)
{
    // Milliseconds. After the last change a source waits so long, because more follows.
    public const int Quiet = 10_000;
    // But not for ever: six times that after the first change, or a copy of an hour would show nothing before its end.
    private const int Patience = 6;
    // A source rests ten times as long as its search took. When nothing came of it twice as long, up to this many times the quiet: 5 minutes.
    private const int Share = 10, Longest = 30, MostDoublings = 10;
    // What is only half there is mostly whole a moment later. So long after the last change nobody waits longer than twice the quiet for it.
    private const int Soon = 12;
    // What cannot be read is tried so often. A folder without rights or a damaged file stays as it is until somebody changes something.
    private const int Tries = 6;

    private sealed class Turn
    {
        internal long? First, Ended; // The first change that no search has seen yet, and the end of the last search.
        internal long Last, Length, Happened; // Happened: the last change from outside.
        internal int InVain, Failures; // Failures: how often in a row something could not be read.
        internal bool Unfinished;
    }

    private readonly Dictionary<string, Turn> all = new(StringComparer.Ordinal);
    private Turn Of(string source) => all.TryGetValue(source, out var one) ? one : all[source] = new();

    public void Changed(string source, long now)
    {
        var one = Of(source);
        one.First ??= now;
        one.Last = one.Happened = now;
        one.Failures = 0;
    }

    // It has to search, whatever was in vain before: after a game, or when the player comes back. Soon: without waiting for quiet.
    public void Must(string source, long now, bool soon = false)
    {
        var one = Of(source);
        // What was open before the game waits as long as what is new.
        (one.First, one.Last, one.InVain, one.Failures, one.Happened) = (now, soon ? now - quiet : now, 0, 0, now);
    }

    // The sources that search now. Asked once, the caller searches them and says how it ended.
    public string[] Take(long now)
    {
        string[] due = [.. all.Where(one => one.Value.First is { } first && (now - one.Value.Last >= quiet || now - first >= (long)Patience * quiet) &&
            (one.Value.Ended is not { } ended || now - ended >= Rest(one.Value))).Select(one => one.Key).Order(StringComparer.Ordinal)];
        foreach (var source in due) all[source].First = null;
        return due;
    }

    // Everything is searched now, whatever there is news of.
    public void TakeAll()
    {
        foreach (var one in all.Values) one.First = null;
    }

    // Length is how long it took. Changed: the library is not the same any more. Unfinished: something was still being copied, so the source
    // looks again. Failed: something could not be read.
    public void Ended(string source, long now, long length, bool changed, bool unfinished, bool failed = false)
    {
        var one = Of(source);
        // The clock goes on while the PC sleeps. A night in the middle of a search would be a rest of days, so no search counts more than a minute.
        (one.Ended, one.Length) = (now, Math.Min(length, 6L * quiet));
        one.InVain = changed ? 0 : Math.Min(one.InVain + 1, MostDoublings);
        one.Unfinished = unfinished || failed;
        one.Failures = failed ? Math.Min(one.Failures + 1, Tries) : 0;
        if (!unfinished && !(failed && one.Failures < Tries)) return;
        one.First ??= now;
        one.Last = now;
    }

    private long Rest(Turn one)
    {
        long least = Math.Max(quiet, Share * one.Length);
        // The first time in vain says nothing yet: a folder comes before its program.
        long most = one.Unfinished && one.Ended - one.Happened < (long)Soon * quiet ? 2L * quiet : (long)Longest * quiet;
        return Math.Max(least, Math.Min(most, least << Math.Max(0, one.InVain - 1)));
    }
}

/// <summary>Whether the player has just come back to Sofaro. Whatever they did elsewhere, no folder may have told of it. Not more often than
/// once a minute, and what had to be left out is made up for. The start of Sofaro is no return.</summary>
public sealed class ReturnRule
{
    public const int Apart = 60_000;
    private bool front = true, owed;
    private long? last;

    // Once per picture. On: the player wants it, and no game runs.
    public bool Frame(bool on, bool focused, long now)
    {
        owed |= focused && !front;
        front = focused;
        if (!owed || !on || !focused || now - last < Apart) return false;
        (owed, last) = (false, now);
        return true;
    }
}
