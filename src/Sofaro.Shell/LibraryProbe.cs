using System.Diagnostics;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

internal sealed class LibraryProbe : IDisposable
{
    private readonly Process process = Process.GetCurrentProcess();
    private readonly StreamWriter log;
    private readonly long start;
    private readonly Func<(long Textures, long Objects)> renderer;
    private (string Kind, long Input, int Count)? pending;
    private readonly Func<(long Texture, long Buffer, long Video)>? gpu;
    private long sample, peakPrivate, peakWorking;
    private bool full, ready;

    internal LibraryProbe(string folder, Func<(long Textures, long Objects)>? renderer = null,
        Func<(long Texture, long Buffer, long Video)>? gpu = null)
    {
        this.gpu = gpu;
        this.renderer = renderer ?? (() => default);
        start = Stopwatch.GetTimestamp() - (long)((DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalSeconds * Stopwatch.Frequency);
        log = new(Path.Combine(folder, "library.csv"));
        log.WriteLine("Event,StartQpc,DrawQpc,Count,PrivateBytes,WorkingSet,ManagedBytes,HeapSizeBytes,TextureBytes,ObjectCount");
    }

    internal void Change(string kind, long input, int count)
    {
        if (pending is { } previous)
            log.WriteLine($"superseded,{previous.Input},,{previous.Count},,,,,,");
        pending = (kind, input, count);
    }

    internal void GameFrame(bool playing, string game)
    {
        log.WriteLine($"{(playing ? "playing" : "resume")},{game}");
        log.Flush();
    }

    private long peakCovers;

    internal void Draw(long now, int count, bool enabled, long covers = 0, long budget = 0, int width = 0, int height = 0, long placeholders = 0)
    {
        bool flush = false;
        if (!full)
        {
            log.WriteLine($"full,{start},{now},{count},,,,,,");
            full = flush = true;
        }
        if (!ready && enabled)
        {
            log.WriteLine($"usable,{start},{now},{count},,,,,,");
            ready = flush = true;
        }
        if (ready) log.WriteLine($"frame,,{now},{count},,,,,,");
        if (pending is { } item)
        {
            log.WriteLine($"{item.Kind},{item.Input},{now},{item.Count},,,,,,");
            pending = null;
            flush = true;
        }
        peakCovers = Math.Max(peakCovers, covers);
        if (sample == 0 || now - sample >= Stopwatch.Frequency)
        {
            sample = now;
            if (budget > 0) log.WriteLine($"shelf,,{now},{count},{peakCovers},{budget},{width},{height},{placeholders},");
            if (gpu != null)
            {
                var (texture, buffer, video) = gpu();
                // GPU rows end in texture, buffer and total video bytes.
                log.WriteLine($"gpu,,{now},,,,,{texture},{buffer},{video}");
            }
            var (bytes, working) = OwnMemory.Used();
            peakPrivate = Math.Max(peakPrivate, bytes);
            peakWorking = Math.Max(peakWorking, working);
            var (textures, objects) = renderer();
            var managed = GC.GetTotalMemory(false);
            var heap = GC.GetGCMemoryInfo().HeapSizeBytes;
            log.WriteLine($"memory,,{now},,{bytes},{working},{managed},{heap},{textures},{objects}");
            log.WriteLine($"maximum,,{now},,{peakPrivate},{peakWorking},,,,");
            flush = true;
        }
        if (flush) log.Flush();
    }

    public void Dispose()
    {
        log.Dispose();
        process.Dispose();
    }
}
