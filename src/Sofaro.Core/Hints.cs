namespace Sofaro.Core;

public enum Hint { Keyboard, PlayStation, Xbox, Neutral }

public sealed class Hints
{
    private readonly Dictionary<(int Device, string Control), int> levels = new();
    public Hint Current { get; private set; }

    public void Keyboard() => Current = Hint.Keyboard;

    public void Connection(int device)
    {
        foreach (var key in levels.Keys.Where(k => k.Device == device).ToArray())
            levels.Remove(key);
    }

    private static int Level(float value) => value > .5f ? 1 : value < -.5f ? -1 : 0;

    public bool WouldChange(int device, string control, float value) =>
        levels.GetValueOrDefault((device, control)) != Level(value);

    public bool Change(int device, string control, float value, int vendor, bool xinput)
    {
        var key = (device, control);
        var level = Level(value);
        if (levels.GetValueOrDefault(key) == level) return false;
        levels[key] = level;
        if (level == 0) return true; // Probe releases without taking over the hints.
        Use(vendor, xinput);
        return true;
    }

    public void Use(int vendor, bool xinput) => Current = vendor == 0x054c ? Hint.PlayStation :
        vendor == 0x045e || xinput ? Hint.Xbox : Hint.Neutral;
}
