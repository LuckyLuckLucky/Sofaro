namespace Sofaro.Core;

// What makes the room behind the games live: the camera drifts a little, the light breathes, dust hangs in it. Everything follows from the
// time alone, so it can stop and go on anywhere.
public static class RoomLife
{
    public const int Motes = 90;
    public const float DustHeight = 2.3f, DustLeft = -1.2f, DustWidth = 4.6f, DustBack = -2.6f, DustDepth = 4.4f;

    // How far the camera is from its place. Slow enough that nobody sees it move, only that the picture is never still.
    public static (float X, float Y, float Z) Drift(double time) =>
        (Wave(time, .21, 0) * .16f, (Wave(time, .29, 1) - MathF.Sin(1)) * .045f, Wave(time, .17, 0) * .10f);

    // The two lights go against each other: one grows while the other gets weaker.
    public static float Breath(double time, bool other) => 1 + (other ? -1 : 1) * .13f * Wave(time, .55, 0);

    // Light is 0 where a mote appears and goes, at the bottom and the top, and outside of the light.
    public static (float X, float Y, float Z, float Light) Mote(int number, double time)
    {
        float own = number * 2.399f, pace = .35f + number % 7 * .09f;
        float x = DustLeft + number * .6180f % 1 * DustWidth + Wave(time, .11 * pace, own) * .35f;
        float y = (float)((number * .7549 + time * .012 * pace) % 1) * DustHeight;
        float z = DustBack + number * .5698f % 1 * DustDepth;
        float edge = Math.Min(1, Math.Min(y, DustHeight - y) * 4), beam = Math.Clamp(1 - Math.Abs(x - 1) / 2.4f, 0, 1);
        return (x, y, z, edge * beam * (.62f + .38f * Wave(time, .7 * pace, own)));
    }

    private static float Wave(double time, double speed, double from) => (float)Math.Sin(time * speed + from);
}

// Which picture is on the wall, and how strongly. The old one goes before the new one comes. A picture is given back as soon as it is neither
// on the wall nor the latest one, because it lies in the memory of the graphics card.
public sealed class WallShow<T>(Action<T> free) where T : class
{
    public const float Seconds = .35f;
    private T? ready;
    private bool wanted;

    public T? On { get; private set; }
    public float Strength { get; private set; }

    // The latest picture there is, and whether it belongs to what is selected now.
    public void Give(T? picture, bool fits)
    {
        wanted = fits && picture != null;
        if (ReferenceEquals(picture, ready)) return;
        var old = ready;
        ready = picture;
        if (old != null && !ReferenceEquals(old, On)) free(old);
    }

    // True: something is to be drawn. Without fading it changes in one step.
    public bool Tick(float seconds, bool fades)
    {
        var (on, strength) = (On, Strength);
        bool right = wanted && ReferenceEquals(On, ready);
        float step = fades ? seconds / Seconds : 1;
        if (!right)
        {
            Strength = On == null ? 0 : Math.Max(0, Strength - step);
            if (Strength <= 0) Hang(wanted ? ready : null);
            if (!fades && On != null) Strength = 1;
        }
        else Strength = Math.Min(1, Strength + step);
        return !ReferenceEquals(on, On) || strength != Strength;
    }

    private void Hang(T? next)
    {
        if (ReferenceEquals(On, next)) return;
        var old = On;
        On = next;
        if (old != null && !ReferenceEquals(old, ready)) free(old);
    }

    // Everything is given back at once, for example because a game starts.
    public void Clear()
    {
        var (on, last) = (On, ready);
        (On, ready, wanted, Strength) = (null, null, false, 0);
        if (on != null) free(on);
        if (last != null && !ReferenceEquals(last, on)) free(last);
    }
}
