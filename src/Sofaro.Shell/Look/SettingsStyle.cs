using Godot;

namespace Sofaro.Shell;

internal static partial class Look
{
    internal const float MenuBrightness = .42f;
    internal static Color MenuDim => new(MenuBrightness, MenuBrightness, MenuBrightness);

    // Two soft lights in front of black. Centre and radius are parts of the canvas width and pixels.
    internal static readonly (Color Colour, Vector2 Centre, Vector2 Radius)[] SettingsGlows =
    [
        (new("17304f"), new(.88f, .12f), new(900, 620)),
        (new("3a2016"), new(.78f, 1), new(900, 260))
    ];

    internal static Texture2D Glowing(Color colour) => new GradientTexture2D
    {
        Width = 256,
        Height = 256,
        Fill = GradientTexture2D.FillEnum.Radial,
        FillFrom = new(.5f, .5f),
        FillTo = new(1, .5f),
        Gradient = new Gradient { Offsets = [0, .7f], Colors = [colour, new(colour, 0)] }
    };

    // The room behind rows, darker where text stands. In high contrast the text stands on black.
    internal static Texture2D RoomShade(bool beside, bool high) => new GradientTexture2D
    {
        Width = 512,
        Height = 1,
        FillFrom = new(0, 0),
        FillTo = new(1, 0),
        Gradient = !beside ? new Gradient { Offsets = [0, .5f, 1], Colors = [new(Black, .55f), new(Black, .45f), new(Black, .30f)] }
            : high ? new Gradient { Offsets = [.59f, .64f], Colors = [Black, new(Black, 0)] }
            : new Gradient { Offsets = [.2f, .62f], Colors = [new(Black, .7f), new(Black, 0)] }
    };

    // Black behind the menu, open towards the cases on the right.
    internal static Texture2D MenuShade() => new GradientTexture2D
    {
        Width = 256,
        Height = 1,
        FillFrom = new(0, 0),
        FillTo = new(1, 0),
        Gradient = new Gradient { Offsets = [.38f, .66f], Colors = [Black, new(Black, 0)] }
    };
}
