namespace Sofaro.Core;

// Device is the id of the output it was read from. A value is never written to another one:
// what is quiet on the TV can be far too loud in headphones.
public readonly record struct Volume(int Percent, bool Muted, string Device);

// Every call can block for as long as the driver likes. Null is unknown, for example without a sound device.
public interface IVolume
{
    Volume? Read();
    // Returns what is set afterwards.
    Volume? Set(Volume wanted);
}

// Calls the device on a worker, one call at a time, and sends only the newest wish.
// Again: how long a value counts before the device is asked once more.
public sealed class VolumeControl(IVolume device, Func<Func<Volume?>, Task<Volume?>>? run = null, long again = VolumeControl.ReadAgainMs)
{
    public const int PatienceMs = 2_000;
    public const long ReadAgainMs = 1_000, OnceMs = long.MaxValue / 4; // Once: only when the menu opens.

    private readonly Func<Func<Volume?>, Task<Volume?>> run = run ?? Task.Run;
    private Task<Volume?>? work;
    private Volume? wanted;
    private long begun, readAt;

    // Null: not known yet, or not any more.
    public Volume? Shown { get; private set; }

    // Once per frame, also while the menu is closed: the last wish may still be on its way.
    public void Tick(long now, bool open)
    {
        if (work is { IsCompleted: true } done)
        {
            work = null;
            readAt = now + again;
            // Reading the exception marks it as seen. The device vanished, and that is no crash.
            var seen = done.Exception == null && !done.IsCanceled ? done.Result : null;
            if (seen == null || seen.Value.Device != wanted?.Device) wanted = null;
            if (wanted == null) Shown = seen;
        }
        if (work != null)
        {
            if (now - begun < PatienceMs) return;
            Shown = wanted = null;
            return;
        }
        if (wanted is { } wish)
        {
            wanted = null;
            Begin(() => device.Set(wish));
        }
        else if (!open)
        {
            Shown = null;
            readAt = 0;
        }
        else if (now >= readAt) Begin(device.Read);

        void Begin(Func<Volume?> call)
        {
            begun = now;
            work = run(call);
        }
    }

    // Louder also ends mute. Quieter leaves it alone.
    public void Change(int step)
    {
        if (Shown is { } known)
            Want(known with { Percent = Math.Clamp(known.Percent + step, 0, 100), Muted = known.Muted && step < 0 });
    }

    public void Mute()
    {
        if (Shown is { } known) Want(known with { Muted = !known.Muted });
    }

    private void Want(Volume next)
    {
        if (next == Shown) return;
        Shown = wanted = next;
    }
}
