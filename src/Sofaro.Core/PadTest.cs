namespace Sofaro.Core;

// What one controller reports in this picture. Buttons has one bit for each button, as Godot numbers them.
// Sticks go from -1 to 1, triggers from 0 to 1.
public readonly record struct PadNow(int Id, string Name, uint Buttons = 0, float LeftX = 0, float LeftY = 0, float RightX = 0, float RightY = 0,
    float LeftTrigger = 0, float RightTrigger = 0);

/// <summary>When the page that tests the controllers closes. No button does anything there, so there are three ways out: Back held
/// on one controller, Escape, and nobody pressing anything. The last one works with a broken controller too: a button that chatters, a stick
/// that swings or a cable that is loose does the same thing again and again, and only something that was quiet for a while is a press.</summary>
public sealed class PadTest
{
    public const int HoldMs = 1_000, AloneMs = 60_000, WarnMs = 15_000, QuietMs = 10_000;
    private const float Pushed = .5f; // As everywhere in Sofaro. A stick that never rests in the middle is no press.

    private sealed class Pad
    {
        internal uint Buttons, Pushed;
        internal long? Since; // Since when Back is held.
    }

    private readonly Dictionary<int, Pad> pads = [];
    private bool escapeFree;
    private long? last; // The last press.
    private readonly Dictionary<(int Pad, int Input), long> moved = []; // When each one did something last, also of a controller that is gone.
    private const int Directional = 32, Came = 64; // Behind the buttons: the directions, and that it was connected.

    /// <summary>How much of the time for closing Back is held already, from 0 to 1.</summary>
    public float Held { get; private set; }

    /// <summary>Seconds until the page closes by itself. Null while that is still far away.</summary>
    public int? Alone { get; private set; }

    // Back is the number of its button, which the player can swap. Active: Sofaro is in front. True: close the page.
    public bool Tick(long now, bool active, PadNow[] all, int back, bool escape)
    {
        (Held, Alone) = (0, null);
        if (!active)
        {
            // Nobody knows what happened to the buttons meanwhile.
            pads.Clear();
            (escapeFree, last) = (false, now);
            return false;
        }
        last ??= now;
        foreach (var gone in pads.Keys.Except(all.Select(pad => pad.Id)).ToArray()) pads.Remove(gone);
        bool close = escapeFree && escape;
        escapeFree |= !escape;
        foreach (var pad in all)
        {
            uint pushed = Directions(pad);
            if (!pads.TryGetValue(pad.Id, out var old))
            {
                // What is held already belongs to the page before.
                pads[pad.Id] = new() { Buttons = pad.Buttons, Pushed = pushed };
                if (Fresh(pad.Id, Came, now)) last = now;
                continue;
            }
            uint pressed = pad.Buttons & ~old.Buttons;
            for (int i = 0; i < 32; i++)
            {
                if ((pressed >> i & 1) != 0 && Fresh(pad.Id, i, now)) last = now;
                if (((pushed & ~old.Pushed) >> i & 1) != 0 && Fresh(pad.Id, Directional + i, now)) last = now;
            }
            if ((pressed >> back & 1) != 0) old.Since = now;
            else if ((pad.Buttons >> back & 1) == 0) old.Since = null;
            (old.Buttons, old.Pushed) = (pad.Buttons, pushed);
            if (old.Since is { } since) Held = Math.Max(Held, Math.Min(1, (now - since) / (float)HoldMs));
        }
        long left = AloneMs - (now - last.Value);
        if (left <= WarnMs) Alone = (int)((Math.Max(0, left) + 999) / 1000);
        return close || Held >= 1 || left <= 0;
    }

    private bool Fresh(int pad, int input, long now)
    {
        bool fresh = !moved.TryGetValue((pad, input), out long before) || now - before >= QuietMs;
        moved[(pad, input)] = now;
        return fresh;
    }

    // The buttons without a place of their own on the card, as Godot numbers them. Not every controller has them.
    private static readonly string[] More = ["Share", "Paddle 1", "Paddle 2", "Paddle 3", "Paddle 4", "Touchpad"];
    private const int FirstMore = 15;

    /// <summary>The names of those that are held right now.</summary>
    public static string Others(uint buttons) => string.Join(", ", Enumerable.Range(FirstMore, 32 - FirstMore).Where(i => (buttons >> i & 1) != 0)
        .Select(i => i - FirstMore < More.Length ? More[i - FirstMore] : $"Button {i + 1}"));

    private static uint Directions(PadNow pad)
    {
        uint all = 0;
        ReadOnlySpan<float> axes = [pad.LeftX, pad.LeftY, pad.RightX, pad.RightY, pad.LeftTrigger, pad.RightTrigger];
        for (int i = 0; i < axes.Length; i++)
            if (axes[i] > Pushed) all |= 1u << 2 * i;
            else if (axes[i] < -Pushed) all |= 2u << 2 * i;
        return all;
    }
}
