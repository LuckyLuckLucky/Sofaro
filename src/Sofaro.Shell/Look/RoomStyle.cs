using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

internal static partial class Look
{
    internal static readonly Color White = Colors.White, Black = Colors.Black;
    internal static readonly Color ProbeMark = new(1, 0, 1); // Only for the test of the display, see ProbeFrame.
    internal static Color Tint(Rgb c) => Color.Color8(c.R, c.G, c.B);
    internal static readonly Vector3 Selected = new(.52f, 0, .95f);
    internal static readonly Vector3 At = Selected + Vector3.Up * .7f;
    internal static readonly Vector3 Eye = new(0, 1, 5.3f), Target = new(0, .62f, 0);
    internal const float Fov = 27, AmbientMix = .5f, RimMix = .4f, RowMix = .8f;
    internal static readonly Color Key = new(1, .97f, .93f);
    internal static readonly Vector3 Spill = At + new Vector3(-.25f, 0, .55f);
    internal const float SpillRange = 3.4f, SpillFalloff = 1.5f;
    internal const float Range = 14, Falloff = .8f, AngleFalloff = 1.4f, Blur = 2;
    internal static readonly Vector2 FloorSize = new(40, 24), WallSize = new(40, 14);
    internal static readonly Vector3 FloorPosition = new(0, 0, -4), WallPosition = new(0, 7, -5.2f);
    internal static readonly Color Wall = new(.16f, .16f, .17f);
    internal const float FloorSpecular = .25f, FloorRoughness = .5f, WallRoughness = 1;
    internal record struct Spot(Vector3 Position, Vector3 Target, float Angle, float Size, float Specular);
    internal static readonly Spot KeyLight = new(At + new Vector3(-1.5f, 2.6f, 2.4f), At, 20, .6f, .2f);
    internal static readonly Spot RimLight = new(At + new Vector3(1.4f, 2.3f, -2.2f), At + Vector3.Up * .3f, 24, .3f, 1);
    internal static readonly Spot RowLight = new(new(3.4f, 3.2f, 2.2f), new(2.6f, .6f, -1.2f), 30, .6f, .15f);
    internal record struct Lighting(float Key, float Rim, float Spill, float Reflection,
        float FloorAlpha, float WallFar, float WallMain, float FloorFar, float FloorMain);
    internal static readonly bool Compatibility = RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility";
    // How often each edge is looked at. While a game runs the picture is tiny and needs none of this memory.
    internal const int SamplesBelow4K = 8, SamplesAt4K = 2; // At 4K each one more costs 65 MB on the graphics card.
    internal static Viewport.Msaa Samples(int count) => count switch { 8 => Viewport.Msaa.Msaa8X, 4 => Viewport.Msaa.Msaa4X, 2 => Viewport.Msaa.Msaa2X, _ => Viewport.Msaa.Disabled };
    internal const int GlShadowAtlas = 4096;
    internal const float GlShadowBias = .12f, GlNormalBias = 2f, GlBlur = 3f;
    internal static readonly Lighting Energy = Compatibility
        ? new(5, 14, 1, 2.4f, .60f, .38f, .28f, .22f, .24f)
        : new(5, 14, .6f, 1.5f, .74f, .115f, .085f, .045f, .05f);
    internal static Color Floor => new(.05f, .05f, .056f, Energy.FloorAlpha);
    internal record struct Glow(Vector3 Position, Vector2 Size, float Power, bool Horizontal, bool Far);
    internal static readonly Glow[] Glows = [
        new(new(At.X*2+.1f,1.5f,-5.1f),new(13,8.6f),Energy.WallFar,false,true),
        new(new(At.X*2-.1f,.75f,-5.05f),new(7.4f,4.4f),Energy.WallMain,false,false),
        new(new(At.X-.1f,.004f,At.Z-.3f),new(7,4.6f),Energy.FloorFar,true,true),
        new(new(At.X-.1f,.006f,At.Z+.25f),new(2.9f,1.5f),Energy.FloorMain,true,false)
    ];
    internal const string GlowShader = """
        shader_type spatial;
        render_mode unshaded, blend_add, depth_draw_never, cull_disabled;
        uniform vec4 tint : source_color;
        uniform float energy;
        // The strength is in the colour, and ALPHA is 1. With OpenGL Godot 4.8 remembers "add" from the last thing of the picture before,
        // but its lamps have meanwhile told the graphics card to add without ALPHA. When a light was the last thing, the first ones
        // of the next picture were flat rectangles. Like this both ways give the same.
        void fragment() {
            float d = clamp(1.0 - length(UV - vec2(0.5)) * 2.0, 0.0, 1.0);
            ALBEDO = tint.rgb * energy * pow(d, 2.2);
            ALPHA = 1.0;
        }
        """;

    internal static Godot.Environment Environment() => new()
    {
        BackgroundMode = Godot.Environment.BGMode.Color,
        BackgroundColor = new("020203"),
        AmbientLightSource = Godot.Environment.AmbientSource.Color,
        AmbientLightEnergy = .05f,
        SsaoEnabled = RenderingServer.GetCurrentRenderingMethod() == "forward_plus",
        AdjustmentEnabled = true
    };

    // What the camera makes of the light. A console may look like a photo. A cover keeps the colours it was printed with: the curve for photos
    // makes white grey and washes out red and blue, and together with a strong lamp the bright half of a cover was one white spot (the owner, 120).
    internal static void Develop(Godot.Environment room, bool covers)
    {
        room.TonemapMode = covers ? Godot.Environment.ToneMapper.Linear : Godot.Environment.ToneMapper.Agx;
        (room.TonemapExposure, room.AdjustmentContrast, room.AdjustmentSaturation) = covers ? (1, 1, 1.05f) : (1.15f, 1.06f, 1.12f);
    }

    // The lamps for covers: narrow, so the selected one leads, and without a shadow of the front lamp. That was a cut-off patch on the covers behind.
    internal const float CoverKey = 2.5f, CoverAngle = 12, CoverRow = 1.5f, CoverPower = .25f, CoverGlow = 1.15f;
    internal const float DetailsKey = 1.25f; // There the case is turned away from the lamp.

    // Godot builds one shader per set of features. Every surface has the same set, unused ones
    // at zero, because each further shader costs tens of milliseconds in the first frame.
    internal static StandardMaterial3D Material(Color colour, float roughness) => new()
    {
        AlbedoColor = colour,
        Roughness = roughness,
        TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        ClearcoatEnabled = true,
        Clearcoat = 0,
        EmissionEnabled = true,
        Emission = Black,
        // White without colours at the corners, as in every mesh but the bodies of the cases.
        VertexColorUseAsAlbedo = true,
        VertexColorIsSrgb = true,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled
    };
}
