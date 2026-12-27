namespace Sofaro.Core;

// Windows knows no more than these four steps, so nothing here is ever shown as a percentage.
public enum PadCharge { Empty, Low, Medium, Full }

// Charge is null when the controller has a cable, or when Windows cannot say it.
public readonly record struct PadPower(int Id, PadCharge? Charge);

/// <summary>What is said about the batteries of the controllers. Over Bluetooth Windows can report a full one as empty for ever. So the
/// warning comes only for a controller that had more since it was connected.</summary>
public sealed class PadBatteries
{
    public const int ShownMs = 15_000;

    private sealed class Pad
    {
        internal PadCharge? Now;
        internal bool More, Said;
        internal int Empty; // So many times in a row.
    }

    private readonly Dictionary<int, Pad> pads = [];
    private bool wanted;
    private long? since;

    // All controllers that are connected, after every look.
    public void Read(PadPower[] all)
    {
        foreach (var gone in pads.Keys.Except(all.Select(pad => pad.Id)).ToArray()) pads.Remove(gone);
        foreach (var (id, charge) in all)
        {
            if (!pads.TryGetValue(id, out var pad)) pad = pads[id] = new();
            pad.Now = charge;
            pad.More |= charge > PadCharge.Empty;
            pad.Empty = charge == PadCharge.Empty ? pad.Empty + 1 : 0;
            if (pad.Empty < 2 || !pad.More || pad.Said) continue;
            (pad.Said, wanted, since) = (true, true, null);
        }
        Shown = Text();
        // The batteries were changed, or the controller is off.
        if (!pads.Values.Any(pad => pad is { Said: true, Now: PadCharge.Empty })) wanted = false;
    }

    // A controller came or went. The next one can have the same number.
    public void Gone(int id)
    {
        if (!pads.Remove(id)) return;
        Shown = Text();
        if (!pads.Values.Any(pad => pad is { Said: true, Now: PadCharge.Empty })) wanted = false;
    }

    /// <summary>For the quick menu. Null when no controller has a battery that Windows knows.</summary>
    public string? Shown { get; private set; }

    private string? Text()
    {
        string[] all = [.. pads.OrderBy(pad => pad.Key).Where(pad => pad.Value.Now != null).Select(pad => Word(pad.Value.Now!.Value))];
        return all.Length == 0 ? null : all.Length == 1 ? $"Controller battery: {all[0]}" : $"Controller batteries: {string.Join(", ", all)}";
    }

    // On the page that tests one controller.
    public string? Of(int id) => pads.TryGetValue(id, out var pad) && pad.Now is { } charge ? Word(charge) : null;

    /// <summary>The line on home. Allowed: nothing more important is there now. It waits for that, and then it stays for a while.</summary>
    public string? Line(bool allowed, long now)
    {
        if (!wanted || !allowed) return null;
        since ??= now;
        if (now - since < ShownMs) return "The battery of the controller is nearly empty.";
        wanted = false;
        return null;
    }

    private static string Word(PadCharge charge) => charge == PadCharge.Empty ? "Nearly empty" : charge.ToString();
}
