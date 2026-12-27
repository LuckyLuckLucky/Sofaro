using Godot;

namespace Sofaro.Shell;

// The life in the room, "World of the game".
internal static partial class Look
{
    internal const float MoteSize = .034f, MoteTint = .45f;
    // The picture behind the games is small and soft, as if the camera looked at the case. At the left stands the text, there it is dark.
    internal static readonly Vector2I WallPicture = new(640, 360);
    internal static readonly Vector2 WallShown = new(9.4f, 3.3f);
    // It stands a little below the floor. The camera of the shelf is further away and sees more of the wall, so there it is larger.
    internal const float WallFoot = -.15f, WallOnShelf = 1.36f;
    internal static Vector3 WallStands(float wide) => new(.3f + (wide - 1) * 1.2f, WallFoot + WallShown.Y * wide / 2, -5);
    internal const float WallLight = .30f, WallMirror = .22f, WallTakes = .35f, WallTop = .44f;
    internal const int LifeAfterPictures = 30; // The first pictures after the start have enough to do.

    internal const string DustShader = """
        shader_type spatial;
        render_mode unshaded, blend_add, depth_draw_never, cull_disabled;
        uniform vec4 tint : source_color;
        varying float light;
        void vertex() {
            light = INSTANCE_CUSTOM.x;
            MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0], INV_VIEW_MATRIX[1], INV_VIEW_MATRIX[2], MODEL_MATRIX[3]);
        }
        void fragment() {
            float d = clamp(1.0 - length(UV - vec2(0.5)) * 2.0, 0.0, 1.0);
            ALBEDO = tint.rgb * light * pow(d, 1.6);
            ALPHA = 1.0;
        }
        """;

    internal const string WallShader = """
        shader_type spatial;
        render_mode unshaded, blend_add, depth_draw_never, cull_disabled;
        uniform sampler2D art : source_color, filter_linear_mipmap;
        uniform float energy;
        uniform float crop;
        uniform float middle;
        void fragment() {
            vec2 at = vec2(UV.x, clamp(middle, crop * 0.5, 1.0 - crop * 0.5) + (UV.y - 0.5) * crop);
            float side = smoothstep(0.10, 0.62, UV.x) * smoothstep(1.0, 0.86, UV.x);
            float up = smoothstep(0.0, 0.22, UV.y) * smoothstep(1.0, 0.72, UV.y);
            ALBEDO = textureLod(art, at, 1.2).rgb * energy * side * up;
            ALPHA = 1.0;
        }
        """;
}
