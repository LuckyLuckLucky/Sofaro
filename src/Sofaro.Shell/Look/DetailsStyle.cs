using Godot;

namespace Sofaro.Shell;

internal static partial class Look
{
    // A video holds brightness and colour apart. Which numbers turn them into red, green and blue depends on its kind.
    internal const string TrailerShader = """
        shader_type canvas_item;
        uniform sampler2D colours : filter_linear, repeat_disable;
        uniform bool hd;
        void fragment() {
            float y = 1.16438 * (texture(TEXTURE, UV).r - 0.0627);
            vec2 c = texture(colours, UV).rg - vec2(0.50196);
            COLOR = vec4(hd ? vec3(y + 1.79274 * c.y, y - 0.21325 * c.x - 0.53291 * c.y, y + 2.11240 * c.x)
                : vec3(y + 1.59603 * c.y, y - 0.39176 * c.x - 0.81297 * c.y, y + 2.01723 * c.x), 1.0);
        }
        """;

    // Two pictures lie on each other while they change. Both are added on black, so it does not get darker in the middle.
    // Points: sharp inside and soft only at their borders, or they would flicker while the picture grows.
    internal const string PictureShader = """
        shader_type canvas_item;
        render_mode blend_add;
        uniform float bright = 1.0;
        uniform bool points;
        void fragment() {
            vec2 at = UV;
            if (points) {
                vec2 p = UV / TEXTURE_PIXEL_SIZE, seam = floor(p + 0.5);
                at = (seam + clamp((p - seam) / fwidth(p), -0.5, 0.5)) * TEXTURE_PIXEL_SIZE;
            }
            vec4 c = texture(TEXTURE, at);
            COLOR = vec4(c.rgb, c.a * bright);
        }
        """;

    // The third pose of the selected case, from the render behind the approved picture. The row light is off.
    internal static readonly Vector3 DetailsPosition = new(1.02f, 0, .55f);
    internal static readonly Vector3 DetailsEye = new(0, .98f, 4.75f), DetailsTarget = new(0, .61f, 0);
    internal const float DetailsTurn = 27, DetailsFov = 25, DetailsPower = CoverPower;
}
