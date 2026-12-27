using Godot;

namespace Sofaro.Shell;

internal static partial class Look
{
    internal static readonly Vector3 ShelfEye = new(0, 1, 7), ShelfTarget = new(0, .66f, 0);
    internal const int ShelfShadowAtlas = 2048;
    internal const float ShelfEdgePower = .06f;
    internal const float ShelfFov = 28;
    internal static readonly Vector2I TrialSize = new(3840, 2160);
    internal const int ProgressWidth = 138, ProgressOffset = 19, ProgressStroke = 3;

    internal static (Vector3 Position, float Turn, float Scale, float Power) ShelfPose(float distance)
    {
        float a = Math.Abs(distance), near = Math.Min(1, a), extra = a - near;
        int side = Math.Sign(distance);
        float x = 1.25f + side * .86f * (near * 1.46f + extra * 1.14f);
        float z = .62f * (1 - near) - .12f * extra;
        // shelf.gd negates the outward turn for Godot's Y axis.
        float turn = 9 * (1 - near) - side * 26 * near;
        float light = Math.Max(.12f, 1 - .40f * near - .11f * extra);
        float power = Mathf.Lerp(CoverPower, .03f * light, near);
        if (side < 0) power *= 1 - .75f * near;
        return (new(x, 0, z), turn, 1 - .16f * near, power);
    }
}
