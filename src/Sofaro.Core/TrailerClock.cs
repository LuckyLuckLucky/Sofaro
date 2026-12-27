namespace Sofaro.Core;

// Which moment of a trailer is due. The ear notices a gap much sooner than the eye, so the sound is the clock as long as it
// runs, and the clock of the PC takes over from the same place. It never goes back. All times are seconds.
// From: where in the video it starts.
public sealed class TrailerClock(double from = 0)
{
    private const double Silent = 1, Asleep = 1, Frame = 1 / 60d, Hiccup = .1;
    private double? last, heard;
    private double still, empty;

    public double At { get; private set; } = from;

    // The sound was away for too long. Were it to come back now, it would stay behind the picture to the end.
    public bool Alone { get; private set; }

    // No picture is ready, but more will come. Everything stands still, however long, and the caller holds the sound as well.
    public bool Held { get; private set; }

    // The sound is ready again at exactly this time.
    public void Rejoin() => (Alone, heard, still) = (false, null, 0);

    // The PC slept, or something else held up everything. The caller pauses.
    public bool Slept { get; private set; }

    // Once per frame. Now is one steady clock. Sound is what the player hears at this moment, null without sound and after its end.
    // Waits: the next picture is not there yet. A moment of it is nothing, because a pause in the sound is noticed sooner.
    public void Tick(double now, double? sound, bool plays, bool waits = false)
    {
        double passed = Math.Max(0, now - (last ?? now));
        last = now;
        Slept = plays && passed > Asleep;
        empty = waits ? empty + (plays ? Math.Min(passed, Frame * 3) : 0) : 0;
        Held = empty > Hiccup;
        if (!plays || Held) return;
        if (Slept) passed = Frame;
        if (sound is not { } at || Alone)
        {
            At += passed;
            return;
        }
        // It ran dry for a moment: the picture waits with it. If it does not come back, the picture goes on without it.
        still = heard is { } before && at <= before ? still + passed : 0;
        heard = Math.Max(heard ?? 0, at);
        if (still > Silent) (Alone, At) = (true, At + passed);
        else At = Math.Max(At, at);
    }
}
