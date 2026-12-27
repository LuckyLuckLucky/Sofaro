namespace Sofaro.Shell;

// A colour without Godot, so that the tests read the same values as the screens. Alpha 1 lets nothing through.
internal readonly record struct Shade(string Hex, float Alpha = 1);

// The colours of all text, lines and frames, in two sets. The first one is the approved look. The second one is for "High contrast": text at least
// 7 to 1 against what lies behind it, everything that has to be seen at least 3 to 1 (Xbox accessibility guideline 102). ColourTests calculates both.
// Glow is how much of the soft lights behind the settings is left.
internal sealed record Colours(Shade Text, Shade Dim, Shade Muted, Shade Value, Shade Popup, Shade InkFaint, Shade Faint, Shade SideTrack, Shade Divider, Shade Track,
    Shade SelectedFill, Shade Key, Shade KeyFaint, Shade Ground, int Ring, int CaseFrame, float Glow)
{
    internal const string Ink = "08090d";
    private const string Light = "f5f6fa", White = "ffffff", Black = "000000";

    internal static readonly Colours Approved = new(new(Light), new("d3d6e0"), new("b4b8c6"), new("c3c7d3"), new("23262f"), new(Ink, .55f),
        new(Light, .3f), new(White, .2f), new(Light, .2f), new(White, .22f), new(White, .12f), new(White, .08f), new(White, .03f), new(Black, 0), Look.RingWidth, Look.Frame, 1);

    // Ground lies behind text that stands on a picture. A cover can be white, so it is calculated for white.
    internal static readonly Colours High = new(new(White), new(White), new("e6e8f0"), new(White), new(Ink), new(Ink, .75f),
        new(White, .62f), new(White, .5f), new(White, .6f), new(White, .5f), new(White, .1f), new(White, .08f), new(White, .03f), new(Black, .8f), 8, 9, 0);
}

internal static partial class Look
{
    private static Colours now = Colours.Approved;
    internal static bool HighContrast => ReferenceEquals(now, Colours.High);
    internal static int CaseFrame => now.CaseFrame;

    // Behind text that stands on a picture. Exactly as high as a line, so it never covers the line above.
    internal static bool Grounded => now.Ground.Alpha > 0;
    internal const float GroundAbove = .79f, GroundBelow = .23f;
    internal const int GroundSide = 8;
}
