using System.Collections.Concurrent;

namespace Sofaro.Core;

// A picture as the file holds it: brightness for every point, then colour for every four (NV12), without gaps.
// Hd says which colours are meant: BT.709, otherwise BT.601.
public sealed class TrailerPicture
{
    public byte[] Data = [];
    public int Width, Height;
    public bool Hd;
    public double At;

    // How wide a point is meant to be. Some old videos have no square ones.
    public double Shape = 1;

    // Colour has half the points in both directions.
    public static int Half(int size) => (size + 1) / 2;
}

// One stream of a trailer. It is made, used and closed on one thread. False is the end, trouble is an exception.
public interface ITrailerReader : IDisposable
{
    int Rate { get; }
    int Channels { get; }
    double Length { get; } // Seconds, 0 when nobody knows.
    bool NextPicture(TrailerPicture into);
    // At is the time of the first value.
    bool NextSound(ref float[] data, out int length, out double at);
}

/// <summary>Decodes a trailer on two threads of its own and keeps a little of both ready. Everything public is for the main
/// thread and never waits.</summary>
public sealed class TrailerPlayer
{
    private const int Pictures = 4, Sounds = 16;
    private readonly BlockingCollection<TrailerPicture> pictures = new(Pictures);
    private readonly BlockingCollection<float[]> sounds = new(Sounds);
    private readonly ConcurrentQueue<TrailerPicture> spare = new();
    private readonly CancellationTokenSource stop = new();
    private TrailerPicture? next;
    private volatile string? problem;
    private volatile bool pictureDone, soundDone, soundKnown;
    private volatile int rate, channels;
    private readonly double from;
    private double length, soundFrom;
    private bool closed;

    // Done as soon as both readers are closed and nothing holds the file any more. A game starts only after that.
    public Task Closed { get; }

    // From: pictures before this time are not wanted. The readers begin there or a little before.
    // Open gives the reader for one stream, or null when there is none. It runs on the thread of that stream, and its token
    // ends when the player is closed.
    public TrailerPlayer(Func<CancellationToken, ITrailerReader?> openPicture, Func<CancellationToken, ITrailerReader?> openSound, double from = 0)
    {
        this.from = from;
        Closed = Task.WhenAll(Work("Trailer picture", () => Show(openPicture)), Work("Trailer sound", () => Hear(openSound)));
    }

    private Task Work(string name, Action work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            try { work(); }
            finally { done.SetResult(); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = name }.Start();
        return done.Task;
    }

    private void Show(Func<CancellationToken, ITrailerReader?> open)
    {
        try
        {
            using var reader = open(stop.Token) ?? throw new InvalidDataException("No picture in it");
            Volatile.Write(ref length, reader.Length);
            double last = double.MinValue;
            int count = 0;
            while (!stop.IsCancellationRequested)
            {
                if (!spare.TryDequeue(out var picture)) picture = new();
                if (!reader.NextPicture(picture))
                {
                    if (count == 0) throw new InvalidDataException("No picture in it");
                    break;
                }
                // Damaged: it would wait for a time that is over.
                if (picture.At < last)
                {
                    spare.Enqueue(picture);
                    continue;
                }
                last = picture.At;
                count++;
                // A jump lands at the whole picture before the place.
                if (picture.At < from - .001)
                {
                    spare.Enqueue(picture);
                    continue;
                }
                pictures.Add(picture, stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { problem = error.Message; }
        finally { pictureDone = true; }
    }

    // Without sound, or when it breaks, the picture goes on alone.
    private void Hear(Func<CancellationToken, ITrailerReader?> open)
    {
        try
        {
            using var reader = open(stop.Token);
            if (reader == null) return;
            float[] data = [];
            // Some sound (HE-AAC) says only with its first values how fast it really is.
            if (!reader.NextSound(ref data, out int length, out double at)) return;
            (channels, rate) = (reader.Channels, reader.Rate);
            bool begun = false;
            do
            {
                // Windows starts only near the place of a jump. What lies before it is cut off to the exact value.
                int early = begun ? 0 : (int)Math.Clamp(Math.Round((from - at) * rate), 0, length / channels) * channels;
                if (early == length) continue;
                if (!begun) Volatile.Write(ref soundFrom, at + early / channels / (double)rate);
                sounds.Add(data[early..length], stop.Token);
                begun = soundKnown = true;
            } while (!stop.IsCancellationRequested && reader.NextSound(ref data, out length, out at));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { SoundProblem = error.Message; }
        finally { (soundDone, soundKnown) = (true, true); }
    }

    public int Rate => rate;
    public int Channels => channels;
    public double Length => Volatile.Read(ref length);

    // The time of the first value that Sound gives.
    public double SoundFrom => Volatile.Read(ref soundFrom);
    public string? SoundProblem { get; private set; }

    // Nothing is ready, but more will come, for example over a slow connection. Then the clock stands still.
    public bool Waits => !pictureDone && !HasPicture;

    // The first picture is there, and it is known whether there is sound. Then the clock may start.
    public bool Ready => HasPicture && soundKnown;
    public bool HasPicture => next != null || pictures.Count > 0;

    public bool HasSound => soundKnown && rate > 0;

    // Only after everything before it was shown.
    public string? Problem => pictureDone && !HasPicture ? problem : null;
    public bool Ended => pictureDone && !HasPicture && problem == null && !closed;
    public bool SoundEnded => soundDone && sounds.Count == 0;

    // The newest picture that is due, or null when nothing changes. Skipped counts those that came too late to be seen.
    public TrailerPicture? Due(double at, ref int skipped)
    {
        TrailerPicture? due = null;
        while (!closed && (next != null || pictures.TryTake(out next)))
        {
            if (next!.At > at) break;
            if (due != null)
            {
                skipped++;
                spare.Enqueue(due);
            }
            (due, next) = (next, null);
        }
        return due;
    }

    // The first one, also when its time has not come yet: nothing of another trailer or another place may stay on the screen.
    public TrailerPicture? First()
    {
        if (closed || next == null && !pictures.TryTake(out next)) return null;
        var first = next;
        next = null;
        return first;
    }

    // It is on the screen now, so its memory can be used again.
    public void Back(TrailerPicture picture) => spare.Enqueue(picture);

    public float[]? Sound() => !closed && sounds.TryTake(out var part) ? part : null;

    // At once, also while a slow drive is still opening the file. The threads end behind it.
    public void Close()
    {
        if (closed) return;
        closed = true;
        next = null;
        stop.Cancel();
    }
}
