namespace Sofaro.Core;

/// <summary>While a game starts: how long it already takes, and when the player may let go of it. Not in the first moment, because the
/// button that started the game is often pressed twice.</summary>
public sealed class StartWatch
{
    public const int Patience = 3_000;
    private readonly PressGate gate = new();
    private long? since;

    // Null while no game starts.
    public long? Lasts(long now) => now - since;
    public bool MayLetGo(long now) => Lasts(now) >= Patience;

    // Once per frame. True when the player does not want to wait any longer.
    public bool Tick(LaunchState state, bool focused, Buttons buttons, long now)
    {
        if (state is not (LaunchState.Launching or LaunchState.StartSlow))
        {
            since = null;
            gate.Reset();
            return false;
        }
        since ??= now;
        // The question of a slow start has its own buttons.
        return gate.Press(focused && state == LaunchState.Launching && MayLetGo(now), buttons.Released) && buttons.Back;
    }
}

/// <summary>One line after a game, for some seconds: how long it was, and how long in all.</summary>
public sealed class AfterGame
{
    public const int LineMs = 5_000;
    private const int WaitsMs = 30_000;
    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1);
    private (string Game, TimeSpan Session, long Since, long? Shown)? last;

    public void Ended(string game, OpenSession session, long now)
    {
        last = null;
        // Nobody saw the end of an estimated one, so nobody knows how long it was.
        if (session.End is not { Estimated: false } end || session.Started is not { } started) return;
        var length = end.At - started - TimeSpan.FromMilliseconds(session.AwayMs);
        if (length >= Shortest) last = (game, length, now, null);
    }

    public void Forget() => last = null;

    // Selected: the game the player sees now. Seen: the line would really be on the screen.
    public string? Line(string? selected, bool seen, PlayTime? played, long now)
    {
        if (last is not { } say || !seen || selected != say.Game) return null;
        if (say.Shown == null && now - say.Since > WaitsMs || now - say.Shown > LineMs)
        {
            last = null;
            return null;
        }
        if (say.Shown == null) last = say with { Shown = now };
        return PlayTexts.After(say.Session, played?.Total);
    }
}
