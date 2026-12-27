using Godot;

namespace Sofaro.Shell;

// The set of colours that is in use, for Godot. The values stand in MetricsColours.
internal static partial class Look
{
    private static readonly Dictionary<Shade, Color> ready = [];
    private static Color Of(Shade shade) => ready.TryGetValue(shade, out var colour) ? colour : ready[shade] = new(new Color(shade.Hex), shade.Alpha);

    internal static readonly Color Ink = new(Colours.Ink); // Text on white.
    internal static Color Text => Of(now.Text);
    internal static Color Dim => Of(now.Dim);
    internal static Color Muted => Of(now.Muted);
    internal static Color Value => Of(now.Value);
    internal static Color Popup => Of(now.Popup);
    // A key that leads nowhere, while it is selected and so stands on white.
    internal static Color InkFaint => Of(now.InkFaint);
    internal static Color Faint => Of(now.Faint);
    internal static Color SideTrack => Of(now.SideTrack);
    internal static Color Divider => Of(now.Divider);
    internal static Color Track => Of(now.Track);
    internal static Color KeyFill => Of(now.Key);
    internal static Color KeyFaint => Of(now.KeyFaint);
    internal static Color Ground => Of(now.Ground);
    internal static Color GlowLeft => new(White, now.Glow);

    // The frame around the selection grows inwards, so nothing on the screen moves.
    internal static StyleBoxFlat Framed(StyleBoxFlat box, bool filled = true)
    {
        if (filled) box.BgColor = Of(now.SelectedFill);
        if (box.BorderWidthLeft != now.Ring) box.SetBorderWidthAll(now.Ring);
        return box;
    }
}
