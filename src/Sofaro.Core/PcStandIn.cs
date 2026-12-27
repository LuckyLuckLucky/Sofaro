namespace Sofaro.Core;

// A PC that is only pretended, for every test run and every start from the editor. It remembers what was set and touches nothing.
public sealed class PcStandIn : IPcState
{
    private readonly Dictionary<string, string> now = new() { [PcForGame.Screen] = "1920x1080@60", [PcForGame.Hdr] = "off", [PcForGame.Sound] = "tv" };

    public string Place(string what) => what == PcForGame.Hdr ? "television" : "";

    public string? Get(string what, string place)
    {
        lock (now) return now.GetValueOrDefault(what);
    }

    public bool Set(string what, string place, string value)
    {
        lock (now) now[what] = value;
        return true;
    }

    public bool Has(string what, string place, string value) => Choices(what).Any(one => one.Value == value);

    public (string Value, string Name)[] Choices(string what) => what switch
    {
        PcForGame.Screen => [("3840x2160@60", "3840 × 2160, 60 Hz"), ("1920x1080@60", "1920 × 1080, 60 Hz")],
        PcForGame.Hdr => [("on", "On"), ("off", "Off")],
        _ => [("tv", "Television"), ("headset", "Headset")]
    };
}
