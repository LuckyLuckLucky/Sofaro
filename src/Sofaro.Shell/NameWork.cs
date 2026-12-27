using Sofaro.Core;
using Sofaro.Integrations.Igdb;

namespace Sofaro.Shell;

// Keeps the list of names to check up to date, on a worker. Every other member is used only on the main thread.
internal sealed class NameWork(NamesFile file)
{
    private const long Pause = 3000; // While a search runs, something is new in every picture.
    private readonly NamesNews news = new();
    private Task<NameEntry[]>? work;
    private Dictionary<string, NameEntry> byGame = [];
    private (LibraryView? View, int Changes) seen;
    private NameEntry[]? told;
    private (string Text, long Until)? line;
    private long next;

    // The same object until something changes.
    internal NameEntry[] Open { get; private set; } = [];
    internal string? Row { get; private set; }
    internal NameEntry? Of(string game) => byGame.GetValueOrDefault(game);
    internal NameFinding? Finding(string game) => file.Of(game, DatabaseSources.Igdb);

    // Played gives the last time of every game with a session of Sofaro itself.
    internal void Poll(LibraryView view, Func<Dictionary<string, DateTimeOffset>> played)
    {
        long now = System.Environment.TickCount64;
        if (work is { IsCompleted: true } done)
        {
            work = null;
            if (done.IsFaulted) Godot.GD.PushError($"Names to check: {done.Exception}");
            else if (!Same(done.Result, Open))
            {
                Open = done.Result;
                byGame = Open.ToDictionary(entry => entry.Key.GameId, StringComparer.Ordinal);
                Row = NamesList.Row(Open);
            }
        }
        var state = (view, file.Changes);
        if (work != null || state == seen || now < next && ReferenceEquals(seen.View, view)) return;
        (seen, next) = (state, now + Pause);
        var sessions = played();
        work = Task.Run(() => NamesList.Open(view.Library, file.All, DateOnly.FromDateTime(DateTime.Now), view.Text,
            id => Latest(sessions.TryGetValue(id, out var own) ? own : null, view.Before(id)?.Last)));
    }

    private static bool Same(NameEntry[] a, NameEntry[] b) => a.Length == b.Length && a.Zip(b).All(pair => pair.First with { Hits = [] } is var one && pair.Second.Hits.SequenceEqual(pair.First.Hits) && one == pair.Second with { Hits = one.Hits });

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) => a > b || b == null ? a : b;

    // The line on home. Calm: the player sees home, and nothing runs, starts or has just ended.
    internal string? Say(bool calm, bool searching)
    {
        long now = System.Environment.TickCount64;
        if (line is { } shown) return calm && now < shown.Until ? shown.Text : null;
        // Only when everything a search has found is counted, or the number would be too small.
        if (!calm || searching || work != null || seen.Changes != file.Changes || ReferenceEquals(told, Open)) return null;
        told = Open;
        if (news.Look(Open, quiet: false) is not { } said) return null;
        line = (said.Text, now + 6000);
        Task.Run(() =>
        {
            file.Told(said.Told);
            file.Save();
        });
        return said.Text;
    }

    internal void Save() => file.Save();
}
