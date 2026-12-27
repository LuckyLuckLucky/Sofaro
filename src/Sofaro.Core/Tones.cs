namespace Sofaro.Core;

/// <summary>The six sounds of Sofaro. They are worked out here, so no file of anybody else is shipped: a few sine tones, each
/// with a soft beginning and end. One channel, 16 bits.</summary>
public static class Tones
{
    public const int Rate = 44_100;
    private const double Begin = .006; // Seconds. Shorter clicks.

    // A step is heard hundreds of times, so it is never twice quite the same. In half tones, too little to be a melody.
    private static readonly double[] Steps = [0, .45, -.4, .2, -.7];
    public static int Moves => Steps.Length;

    // Hz, when it begins, how long it is, how loud. Times in seconds.
    private readonly record struct Note(double Pitch, double At, double Length, double Level);

    private static Note[] Notes(Feel feel) => feel switch
    {
        Feel.Move => [new(740, 0, .055, .21)],
        Feel.Accept => [new(587, 0, .09, .34), new(880, .055, .13, .34)],
        Feel.Back => [new(587, 0, .09, .32), new(392, .055, .13, .32)],
        Feel.Refused => [new(196, 0, .08, .36), new(196, .10, .10, .30)],
        Feel.Launch => [new(440, 0, .22, .28), new(659, .09, .26, .28), new(880, .18, .42, .30)],
        _ => [new(659, 0, .20, .24), new(440, .10, .34, .26)]
    };

    public static short[] Of(Feel feel, int step = 0)
    {
        var notes = Notes(feel);
        double pitch = feel == Feel.Move ? Math.Pow(2, Steps[step] / 12) : 1;
        var sound = new double[(int)(notes.Max(n => n.At + n.Length) * Rate) + 1];
        foreach (var note in notes)
        {
            int from = (int)(note.At * Rate), count = (int)(note.Length * Rate);
            for (int i = 0; i < count; i++)
            {
                double time = i / (double)Rate, turn = 2 * Math.PI * note.Pitch * pitch * time;
                // Rises at once, then dies away like something that was struck, and is exactly silent at its end.
                double shape = Math.Min(1, time / Begin) * Math.Pow(1 - i / (double)count, 2.2);
                sound[from + i] += note.Level * shape * (Math.Sin(turn) + .1 * Math.Sin(2 * turn)) / 1.1;
            }
        }
        return [.. sound.Select(value => (short)Math.Round(Math.Clamp(value, -1, 1) * short.MaxValue))];
    }
}

/// <summary>Whether a press is heard, and how much of it. Holding a direction moves ten times a second and must not rattle.</summary>
public sealed class SoundRule
{
    public const int Apart = 60, Row = 220; // Milliseconds.
    private const int Many = 3; // From the fifth step in a row on it is a journey: very soft, and only every second one.
    private long? moved, other;
    private int row;
    private Feel heard;

    // Null: not heard. Soft: 0 is a single press, 1 one of a few in a row, 2 one of many.
    public (Feel Feel, int Soft)? Take(Feel feel, long now)
    {
        if (feel != Feel.Move)
        {
            // The start of a game and a refusal say something, so another sound right before them never takes them away.
            bool says = feel is Feel.Launch or Feel.Refused && feel != heard;
            if (!says && other is { } before && now - before < Apart) return null;
            (other, heard) = (now, feel);
            return (feel, 0);
        }
        if (moved is { } last && now - last < Apart) return null;
        row = moved is { } one && now - one < Row ? row + 1 : 0;
        moved = now;
        return row <= Many ? (feel, Math.Min(row, 1)) : row % 2 == 0 ? (feel, 2) : null;
    }
}
