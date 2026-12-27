using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

internal static partial class Look
{
    internal const int Cases = 6;
    internal const float Edge = .012f, Lip = .016f, Offset = .0015f;
    internal const float FrameGap = .018f, SpineEnergy = .7f;
    internal const float ShellRoughness = .26f, ConsoleRoughness = .58f, ShellCoat = .6f;
    internal static readonly Color CassetteGrey = new(.20f, .20f, .22f), CassetteLabel = new(.50f, .49f, .45f);
    internal const float FrontRoughness = .42f, SpineRoughness = .4f, Coat = .5f, CoatRoughness = .12f;
    internal const float ArtInset = .055f, TitlePixels = .0025f, SpinePixels = .00096f;
    internal const int ArtWidth = 256, ArtHeight = 352;
    internal const int ArtLines = 4, ArtSize = 72, SpineSize = 52;
    // The covers beside the selected one are dark, so white text needs less.
    internal static Color MirrorText => new(White, .25f);
    internal static Color MirrorOutline => new(Black, .25f);
    internal const float ArtLeading = .98f;
    internal static Vector3 Position(int slot) => slot == 0 ? Selected :
        new(1.25f + slot * .58f, 0, .36f - slot * .62f);
    internal static float Turn(int slot) => slot == 0 ? -14 : -30;
    internal static Vector3 EnterPosition => Selected + new Vector3(.04f, 0, .32f);
    internal const float EnterTurn = -23;
    internal static float Brightness(int slot) => slot == 0 ? CoverPower : .04f / (.7f + .3f * slot);

    internal static Texture2D Art(int index, CoverPalette palette)
    {
        using var gradient = new Gradient
        {
            Offsets = [0, .28f, .29f, .48f, .49f, 1],
            Colors = [Tint(palette.Far), Tint(palette.Main), Tint(palette.Far), Tint(palette.Far),
                Tint(palette.Main), Tint(ArtGround(palette))]
        };
        return new GradientTexture2D
        {
            Width = ArtWidth,
            Height = ArtHeight,
            Fill = (index % 3) switch
            {
                0 => GradientTexture2D.FillEnum.Radial,
                1 => GradientTexture2D.FillEnum.Square,
                _ => GradientTexture2D.FillEnum.Linear
            },
            // All three fills reach their final stop below the midpoint.
            FillFrom = new(.58f, .82f),
            FillTo = new(.58f, .52f),
            Gradient = gradient
        };
    }
}
