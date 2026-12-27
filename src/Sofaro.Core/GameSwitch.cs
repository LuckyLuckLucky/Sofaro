namespace Sofaro.Core;

public enum Front { Sofaro, Game, Other }
public enum SwitchState { Off, Game, Sofaro, Unknown }
public enum SwitchRequest { None, SofaroToFront, GameToFront }

// Which side is in front while a game runs, always from the observed foreground window.
// Return values of window calls prove nothing. Times are milliseconds of one steady clock.
public sealed class GameSwitch
{
    private const long NeverInFront = 10_000, BetweenAttempts = 100, Answer = 2_000;
    private const int MaxAttempts = 3;

    private long started, asked;
    private bool seen, wanted;
    private int attempts;

    public SwitchState State { get; private set; }
    // Sofaro draws in its own menus and on the running game, never behind the game.
    public bool Picture => State is SwitchState.Off or SwitchState.Sofaro;
    public bool Armed => State is SwitchState.Game or SwitchState.Sofaro;
    public bool NoAnswer { get; private set; }
    // The attempt that brought Sofaro to the front, or -1 after three refusals. Reset by the next hold.
    public int Attempt { get; private set; }
    // The player has opened the menu. Sofaro also comes to the front by itself, when a game has no window yet, changes it or is just ending.
    public bool Asked { get; private set; }

    // A game found after a restart may have been in front for hours, so there is nothing to wait for.
    public void Start(long now, bool recovered)
    {
        State = SwitchState.Unknown;
        started = now;
        seen = recovered;
        Forget();
        NoAnswer = false;
        Asked = false;
        Attempt = 0;
    }

    public void End()
    {
        State = SwitchState.Off;
        Asked = false;
        Forget();
        NoAnswer = false;
    }

    // Disconnect, focus loss: an unfinished wish to go back is gone.
    public void Cancel() => wanted = false;

    // There was no certain window to ask for, so there is no answer to wait for either.
    public void NotFound() => attempts = 0;

    private void Forget()
    {
        wanted = false;
        attempts = 0;
        asked = 0;
    }

    // Once per frame while the game runs, after its end has been checked. Fired is the shortcut,
    // confirm is A or B on the running game. Going back waits until everything is released.
    public SwitchRequest Tick(long now, Front front, bool fired, bool confirm, bool released)
    {
        var next = front switch
        {
            Front.Game => SwitchState.Game,
            Front.Other => SwitchState.Unknown,
            // Right after a launch the game still has to appear. Stay dark for that long.
            _ => seen || now - started >= NeverInFront ? SwitchState.Sofaro : SwitchState.Unknown
        };
        seen |= front == Front.Game;
        if (next != State)
        {
            Asked = next == SwitchState.Sofaro && attempts > 0;
            if (Asked) Attempt = attempts;
            State = next;
            Forget();
            NoAnswer = false;
            // The press belongs to the side that was in front when it began.
            return SwitchRequest.None;
        }
        return State switch
        {
            SwitchState.Game => ToSofaro(now, fired),
            SwitchState.Sofaro => ToGame(now, fired || confirm, released),
            _ => SwitchRequest.None
        };
    }

    private SwitchRequest ToSofaro(long now, bool fired)
    {
        if (fired && attempts == 0) Attempt = 0;
        else if (attempts == 0 || now - asked < BetweenAttempts) return SwitchRequest.None;
        if (attempts == MaxAttempts)
        {
            Attempt = -1;
            attempts = 0;
            return SwitchRequest.None;
        }
        attempts++;
        asked = now;
        return SwitchRequest.SofaroToFront;
    }

    private SwitchRequest ToGame(long now, bool pressed, bool released)
    {
        if (attempts > 0)
        {
            // One request at a time. A hung game must not collect them.
            if (now - asked < Answer) return SwitchRequest.None;
            attempts = 0;
            NoAnswer = true;
        }
        wanted |= pressed;
        if (!wanted || !released) return SwitchRequest.None;
        wanted = false;
        NoAnswer = false;
        attempts = 1;
        asked = now;
        return SwitchRequest.GameToFront;
    }
}
