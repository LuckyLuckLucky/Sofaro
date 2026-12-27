namespace Sofaro.Core;

// View and Menu held together on one pad. Fed by button events, because a press and release
// between two frames must cancel too: A+B+View+Menu is a soft reset in GBA games.
// Times are milliseconds of one steady clock.
public sealed class HoldShortcut
{
    public const string View = "Back", Menu = "Start"; // Godot's names for the two buttons
    private const long LongestFrame = 100;
    // Nobody says that a new pad is at rest. What it reports this early was already held when it came.
    private const long Settling = 1000;

    private sealed class Pad
    {
        public readonly HashSet<string> Down = [];
        public bool Spoiled; // until everything on this pad is released
        public long? Since;
    }

    private readonly Dictionary<int, Pad> pads = [];
    private readonly Dictionary<int, long> arrived = [];
    private long? last;

    // Digital buttons only. Sticks and triggers do not count.
    public void Button(int device, string button, bool down, long now)
    {
        // Seen on the real screen: while Sofaro is in front, View and Menu together also report Guide.
        if (button == "Guide") return;
        if (!pads.TryGetValue(device, out var pad)) pads[device] = pad = new();
        if (down)
        {
            pad.Down.Add(button);
            pad.Spoiled |= button is not (View or Menu) || arrived.TryGetValue(device, out var since) && now - since < Settling;
        }
        else pad.Down.Remove(button);
        if (pad.Down.Count == 0) pad.Spoiled = false;
        if (pad.Spoiled || !pad.Down.Contains(View) || !pad.Down.Contains(Menu)) pad.Since = null;
        else pad.Since ??= now;
    }

    // Releases can be missed while another window is in front and nothing listens.
    public void Reset() => pads.Clear();

    // The controller that fired last.
    public int Device { get; private set; }

    // The controller is gone or has just come. Buttons it brings along count only after a full release.
    public void Connection(int device, long now)
    {
        pads.Remove(device);
        arrived[device] = now;
    }

    // Whatever is held now counts only after a full release.
    public void Cancel()
    {
        foreach (var pad in pads.Values)
        {
            pad.Spoiled = pad.Down.Count > 0;
            pad.Since = null;
        }
    }

    // Once per frame. True once per hold, also when one pad is seen as two devices.
    public bool Frame(long now, bool armed, int holdMs)
    {
        bool late = now - last > LongestFrame;
        last = now;
        if (!armed || late)
        {
            Cancel();
            return false;
        }
        int? device = null;
        foreach (var (id, pad) in pads)
            if (now - pad.Since >= holdMs) device ??= id;
        if (device == null) return false;
        Device = device.Value;
        Cancel();
        return true;
    }
}
