using Sofaro.Core;

namespace Sofaro.Shell;

internal enum GameMoment { Starts, Runs, Ended, Front }

// The one place that tells what happens to a game. It listens to the journal, because only that sees the whole session.
// Front: Sofaro has the screen and the buttons again. The reason is there only when a start failed, and then Front follows at once.
internal sealed class GameNews(ISessionJournal inner) : ISessionJournal
{
    private readonly List<(GameMoment Moment, OpenSession Session)> waiting = [];
    private (Guid Run, GameMoment Moment)? last;

    internal event Action<GameMoment, OpenSession, string?>? Happened;

    // Once per frame, never in the middle of a start or a return.
    internal void Tell()
    {
        if (waiting.Count == 0) return;
        var all = waiting.ToArray();
        waiting.Clear();
        foreach (var (moment, session) in all) Happened?.Invoke(moment, session, session.Failure?.Cause);
    }

    private void Note(GameMoment moment, OpenSession session)
    {
        bool same = last?.Run == session.Run;
        if (same && last!.Value.Moment >= moment) return;
        if (moment == GameMoment.Front && !(same && last!.Value.Moment == GameMoment.Ended)) waiting.Add((GameMoment.Ended, session));
        waiting.Add((moment, session));
        last = (session.Run, moment);
    }

    public void Save(OpenSession session)
    {
        // A locked disk hides nothing that happened. But a start that cannot be saved is none.
        if (session.Returned != null || session.Failure != null) Note(GameMoment.Front, session);
        else if (session.End != null) Note(GameMoment.Ended, session);
        else if (session.Started != null) Note(GameMoment.Runs, session);
        inner.Save(session);
        Note(GameMoment.Starts, session);
    }

    public bool Locked => inner.Locked;
    public OpenSession? Load() => inner.Load();
    public void Clear() => inner.Clear();
    public void LogOnce(OpenSession session, string name, DateTimeOffset at, string? cause = null, double? returnMs = null) => inner.LogOnce(session, name, at, cause, returnMs);
    public bool Complete(OpenSession session, DateTimeOffset usable, double returnMs, string? cause) => inner.Complete(session, usable, returnMs, cause);
}
