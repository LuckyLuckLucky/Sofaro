namespace Sofaro.Core;

/// <summary>Sound with more than two channels for two speakers. Speech is mostly in the centre, so it goes to both sides. All
/// parts together never get louder than the loudest value.</summary>
public static class StereoMix
{
    private const float Part = .7f;

    // How much of each channel goes to the left and to the right. The order is that of Windows: front left, front right, centre,
    // bass, back left, back right, side left, side right. With seven the centre at the back stands before the sides. The bass is left
    // out, as everywhere: small speakers only rattle.
    private static readonly (float Left, float Right)[][] All =
    [
        [(1, 1)],
        [(1, 0), (0, 1)],
        [(1, 0), (0, 1), (Part, Part)],
        // Two in the back, or a centre and one in the back. Nobody says which, so both go to both sides.
        [(1, 0), (0, 1), (Part, Part), (Part, Part)],
        [(1, 0), (0, 1), (Part, Part), (Part, 0), (0, Part)],
        [(1, 0), (0, 1), (Part, Part), (0, 0), (Part, 0), (0, Part)],
        [(1, 0), (0, 1), (Part, Part), (0, 0), (Part, Part), (Part, 0), (0, Part)],
        [(1, 0), (0, 1), (Part, Part), (0, 0), (Part, 0), (0, Part), (Part, 0), (0, Part)]
    ];

    // One value of every channel.
    public static (float Left, float Right) Of(ReadOnlySpan<float> values)
    {
        if (values.Length is 0) return default;
        var parts = All[Math.Min(values.Length, All.Length) - 1];
        float left = 0, right = 0, all = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            left += values[i] * parts[i].Left;
            right += values[i] * parts[i].Right;
            all += parts[i].Left; // Both sides have the same sum.
        }
        return (left / all, right / all);
    }
}
