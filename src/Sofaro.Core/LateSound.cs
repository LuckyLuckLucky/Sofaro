namespace Sofaro.Core;

/// <summary>Sound that comes back while the picture went on without it. It begins again at the place of the picture, to one
/// value, and only when enough is there. From: the time of the first value.</summary>
public sealed class LateSound(double from, int rate, int channels)
{
    private const double Enough = 1, Louder = .01;
    private readonly Queue<float[]> parts = new();
    private long before, ready; // Moments of sound that are gone, and those that wait.
    private int cut; // Of the first part.

    public double From => from + before / (double)rate;

    public void Add(float[] part)
    {
        parts.Enqueue(part);
        ready += part.Length / channels;
    }

    // Null while there is not enough from this time on. What lies before it is thrown away.
    public float[]? At(double time)
    {
        long early = Math.Clamp((long)Math.Round((time - From) * rate), 0, ready);
        (before, ready) = (before + early, ready - early);
        for (early *= channels; early > 0;)
        {
            int some = (int)Math.Min(early, parts.Peek().Length - cut);
            (cut, early) = (cut + some, early - some);
            if (cut < parts.Peek().Length) continue;
            parts.Dequeue();
            cut = 0;
        }
        if (ready < Enough * rate) return null;
        var all = new float[ready * channels];
        int at = 0;
        foreach (var part in parts)
        {
            part.AsSpan(cut).CopyTo(all.AsSpan(at));
            at += part.Length - cut;
            cut = 0;
        }
        // Against a click.
        int soft = (int)(Louder * rate);
        for (int i = 0; i < soft * channels; i++) all[i] *= i / channels / (float)soft;
        parts.Clear();
        ready = 0;
        return all;
    }
}
