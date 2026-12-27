namespace Sofaro.Core;

/// <summary>Everything a controller holds right now. Sticks from -1 to 1, right and down are positive, triggers from 0 to 1. Buttons has one bit for each PadPart up to Menu.</summary>
public readonly record struct PadState(double LeftX = 0, double LeftY = 0, double RightX = 0, double RightY = 0, double LeftTrigger = 0, double RightTrigger = 0, uint Buttons = 0)
{
    public bool Holds(PadPart part) => (Buttons >> (int)part & 1) != 0;
    public static uint Bit(PadPart part) => 1u << (int)part;
}

/// <summary>What goes to the game now: the mouse pushed by X and Y, notches of the wheel (up is positive), and the keys that change, by the ids of PcKeys. Up comes before Down.</summary>
public sealed record PadStep(int X, int Y, int Wheel, string[] Up, string[] Down)
{
    public static readonly PadStep Nothing = new(0, 0, 0, [], []);
    public bool IsNothing => X == 0 && Y == 0 && Wheel == 0 && Up.Length == 0 && Down.Length == 0;
}

/// <summary>Turns a controller into the keys and the mouse of one game. Pure rules: who reads the controller and who sends stands elsewhere.</summary>
/// <remarks>One button is one key: no macros, no rapid fire, no help with aiming. View and Menu are sent when they are let go, and not at all when both were down,
/// because both together lead to Sofaro. What was held before it began means nothing until it is let go.</remarks>
public sealed class PadKeys(PadSetup setup, IReadOnlyDictionary<string, string>? game = null)
{
    public const int HeldMs = 300;
    private const int TapMs = 40; // So long a key stays down that is only sent when the button is let go. A game that looks once a picture must see it.
    private const double Inside = .15, Outside = .10, Longest = .1;
    private const double View = 1_400, Pointer = 800; // Pushes a second with the stick at its edge and the speed in the middle.
    private const double UpDown = .7, Aiming = .6, Fast = 1.6, FastAfter = .35, FastWithin = .5;
    private const double Walks = .38; // The part of the direction that counts as one of the four keys: eight ways, each as wide as the others.
    private const double AtEdge = .95, OffEdge = .85, Pulled = .5, LetGo = .35;
    private const double Notches = 11;

    private readonly IReadOnlyDictionary<PadPart, PadBind> binds = setup.Binds(game);
    private readonly Dictionary<PadPart, double> since = []; // How long each part is down, in ms.
    private readonly List<(string Key, double Left)> taps = [];
    private readonly HashSet<PadPart> spent = []; // Its long press has done something, or it was part of the way to Sofaro. Letting go sends nothing.
    private readonly HashSet<PadPart> stale = []; // Held since before.
    private HashSet<string> down = [];
    private bool ready, edge, left, right;
    private double x, y, wheel, fast;
    private bool? shown, chosen; // Whether the game shows its pointer, and what the player has chosen against that.
    private (bool? Before, bool Now) turned; // View has just changed that and is still down.

    /// <summary>True: the stick moves the pointer of a menu and A clicks.</summary>
    public bool Points => setup.Preset.Pointer || (chosen ?? shown ?? false);

    /// <summary>Shows: whether the game shows the pointer of Windows, null when nobody knows.</summary>
    public PadStep Tick(PadState now, double seconds, bool? shows = null)
    {
        seconds = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, Longest) : 0;
        bool before = Points;
        if (shows != null && shows != shown) (shown, chosen) = (shows, null); // The game has changed by itself, so the choice from before is over.
        var held = Held(now);
        if (!ready)
        {
            ready = true;
            stale.UnionWith(held);
        }
        stale.IntersectWith(held);
        held.ExceptWith(stale);

        int notches = 0;
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        if (!now.Holds(PadPart.View)) turned = default;
        if (now.Holds(PadPart.View) && now.Holds(PadPart.Menu))
        {
            foreach (var part in new[] { PadPart.View, PadPart.Menu }) if (held.Contains(part)) spent.Add(part);
            // It was the way to Sofaro and no change of the pointer.
            if (turned.Now) chosen = turned.Before;
            turned = default;
        }
        foreach (var part in held)
        {
            bool fresh = !since.TryGetValue(part, out double ms);
            since[part] = ms += fresh ? 0 : seconds * 1000;
            if (Of(part) is var bind && Late(part, bind))
            {
                if (ms < HeldMs || spent.Contains(part) && bind?.Held == null) continue;
                if (part == PadPart.View && !setup.Preset.Pointer)
                {
                    spent.Add(part);
                    turned = (chosen, true);
                    chosen = !Points;
                }
                else if (bind?.Held is { } other && !(spent.Contains(part) && part is PadPart.View or PadPart.Menu))
                {
                    spent.Add(part);
                    wanted.Add(other);
                }
            }
            else if (bind != null)
            {
                if (Notch(bind.Key) is not 0 and var one) notches += fresh ? one : 0;
                else wanted.Add(bind.Key);
            }
        }
        foreach (var part in since.Keys.Where(part => !held.Contains(part)).ToArray())
        {
            since.Remove(part);
            if (!spent.Remove(part) && Of(part) is { } bind && Late(part, bind))
            {
                if (Notch(bind.Key) is not 0 and var one) notches += one;
                else taps.Add((bind.Key, TapMs));
            }
        }
        // Another meaning of every button. What is held now would click or jump by surprise.
        if (Points != before)
        {
            stale.UnionWith(held);
            foreach (var part in held.Where(part => part is not (PadPart.View or PadPart.Menu))) { since.Remove(part); spent.Remove(part); }
            wanted.Clear();
            notches = 0;
            (x, y, wheel, fast) = (0, 0, 0, 0);
        }
        for (int i = taps.Count - 1; i >= 0; i--)
        {
            wanted.Add(taps[i].Key);
            taps[i] = taps[i] with { Left = taps[i].Left - seconds * 1000 };
            if (taps[i].Left <= 0) taps.RemoveAt(i);
        }

        Move(now, seconds);
        wheel += notches;
        string[] up = [.. down.Except(wanted)], press = [.. wanted.Except(down)];
        down = wanted;
        return new(Whole(ref x), Whole(ref y), Whole(ref wheel), up, press);
    }

    /// <summary>The game is not in front any more, the menu opens, or the controller is gone. Everything that is down is let go, and what is held then begins anew.</summary>
    public PadStep Release()
    {
        var step = down.Count == 0 ? PadStep.Nothing : new(0, 0, 0, [.. down], []);
        down = [];
        since.Clear();
        taps.Clear();
        spent.Clear();
        stale.Clear();
        (ready, edge, left, right) = (false, false, false, false);
        turned = default;
        (x, y, wheel, fast) = (0, 0, 0, 0);
        return step;
    }

    // In a menu of a game the buttons are those of the pointer, whatever they do while it is played.
    private static readonly Dictionary<PadPart, PadBind> InMenus = new() { [PadPart.A] = new("", "mouse1"), [PadPart.X] = new("", "mouse2"), [PadPart.B] = new("", "esc") };
    private PadBind? Of(PadPart part) => Points && !setup.Preset.Pointer ? InMenus.GetValueOrDefault(part) ?? (part is PadPart.View or PadPart.Menu ? binds.GetValueOrDefault(part) : null) : binds.GetValueOrDefault(part);

    // Only when it is let go one knows what was meant.
    private static bool Late(PadPart part, PadBind? bind) => part is PadPart.View or PadPart.Menu || bind?.Held != null;

    private static int Notch(string key) => PcKeys.Of(key)?.Mouse switch { 4 => 1, 5 => -1, _ => 0 };

    private HashSet<PadPart> Held(PadState now)
    {
        var held = new HashSet<PadPart>();
        for (var part = PadPart.A; part <= PadPart.Menu; part++)
            if (part is not (PadPart.LeftTrigger or PadPart.RightTrigger) && now.Holds(part)) held.Add(part);
        // A little less lets go than what presses, or a trembling finger presses many times.
        if (left = now.LeftTrigger >= (left ? LetGo : Pulled)) held.Add(PadPart.LeftTrigger);
        if (right = now.RightTrigger >= (right ? LetGo : Pulled)) held.Add(PadPart.RightTrigger);
        // The stick that has the four directions. With the pointer in a menu of a game it has none: nobody walks there.
        if (Points && !setup.Preset.Pointer) { edge = false; return held; }
        var (toX, toY, push) = setup.Preset.Pointer ? Push(now.RightX, now.RightY) : Push(now.LeftX, now.LeftY);
        edge = push >= (edge ? OffEdge : AtEdge);
        if (push <= 0) return held;
        if (toY < -Walks) held.Add(PadPart.Forward);
        if (toY > Walks) held.Add(PadPart.Backward);
        if (toX < -Walks) held.Add(PadPart.StepLeft);
        if (toX > Walks) held.Add(PadPart.StepRight);
        // Nobody sprints backwards.
        if (edge && toY < -Walks) held.Add(PadPart.Edge);
        return held;
    }

    private void Move(PadState now, double seconds)
    {
        var (toX, toY, push) = Points ? Push(now.LeftX, now.LeftY) : Push(now.RightX, now.RightY);
        fast = push >= .98 ? fast + seconds : 0;
        double speed = (Points ? Pointer : View) * setup.Speed / PadSetup.Middle * push * push * (1 + (Fast - 1) * Math.Clamp((fast - FastAfter) / FastWithin, 0, 1)) * seconds;
        if (!Points && setup.Kind == "shooter" && left) speed *= Aiming;
        x += toX * speed;
        y += toY * speed * (Points ? 1 : UpDown);
        // In a menu of a game the other stick turns the wheel. Where the pointer is the game itself, that stick moves the map.
        if (!Points || setup.Preset.Pointer) return;
        var (_, roll, turned) = Push(0, now.RightY);
        wheel -= roll * Math.Pow(turned, 1.5) * Notches * seconds;
    }

    private static (double X, double Y, double Push) Push(double x, double y)
    {
        double far = Math.Sqrt(x * x + y * y);
        if (!double.IsFinite(far) || far <= Inside) return default;
        return (x / far, y / far, Math.Min(1, (far - Inside) / (1 - Inside - Outside)));
    }

    // Parts of a push are kept, or a stick that is pushed a little would never move anything.
    private static int Whole(ref double sum)
    {
        int whole = (int)sum;
        sum -= whole;
        return whole;
    }
}
