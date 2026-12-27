using System.Diagnostics;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

internal sealed class StartProbe : IDisposable
{
    private readonly string folder;
    // What was marked before the first picture. Asking for the process and the file takes 10 to 20 ms.
    private readonly List<string> early = [], steps = [];
    private Process? process;
    private StreamWriter? log;
    private readonly Func<(long Texture, long Buffer, long Video)> gpu;
    private bool frame, bound, usable, playing;
    private long? paused;
    private string? pauseSample;

    internal StartProbe(string folder, long ready, Func<(long, long, long)> gpu)
    {
        (this.folder, this.gpu) = (folder, gpu);
        Mark("ready", ready);
    }

    private StreamWriter Open()
    {
        process = Process.GetCurrentProcess();
        var created = process.StartTime.ToUniversalTime();
        long start = Stopwatch.GetTimestamp() - (long)((DateTime.UtcNow - created).TotalSeconds * Stopwatch.Frequency);
        var file = new StreamWriter(Path.Combine(folder, "start.csv"));
        file.WriteLine("Event,Qpc,Frequency,PrivateBytes,ManagedBytes,HeapSizeBytes,TextureBytes,BufferBytes,VideoBytes");
        // Project the OS creation time onto QPC. No managed sampler existed yet.
        file.WriteLine($"process,{start},{Stopwatch.Frequency},,,,,,");
        foreach (var line in early) file.WriteLine(line);
        return file;
    }

    internal void Mark(string name, long? tick = null)
    {
        var line = Sample(name, tick ?? Stopwatch.GetTimestamp());
        if (log == null) early.Add(line);
        else log.WriteLine(line);
    }

    // The first pictures step by step, in a file of their own: start.csv has a fixed order that is checked. While nothing is drawn, a
    // step comes only once.
    private const int Pictures = 6;
    private int picture = 1;
    private string? step;
    internal void Step(string name)
    {
        if (picture > Pictures || step == name) return;
        steps.Add($"{picture}:{step = name},{Stopwatch.GetTimestamp()},{Stopwatch.Frequency}");
    }

    private string Sample(string name, long now)
    {
        var bytes = OwnMemory.Used().Private;
        // The non-collecting estimate can go negative during concurrent allocations.
        // Leave it unavailable in that case. Never force a GC in a timing probe.
        long? managed = GC.GetTotalMemory(false);
        if (managed < 0) managed = null;
        var heap = GC.GetGCMemoryInfo().HeapSizeBytes;
        var (texture, buffer, video) = gpu();
        return $"{name},{now},{Stopwatch.Frequency},{bytes},{managed},{heap},{texture},{buffer},{video}";
    }

    internal void Frame(long now, bool allBound, bool enabled)
    {
        Step("drawn");
        if (++picture == Pictures + 1) File.WriteAllLines(Path.Combine(folder, "steps.csv"), steps);
        log ??= Open();
        if (frame && (bound || !allBound) && (usable || !enabled)) return;
        if (!frame) Mark("frame", now);
        if (!bound && allBound) Mark("bound", now);
        if (!usable && enabled) Mark("usable", now);
        frame = true;
        bound |= allBound;
        usable |= enabled;
        log.Flush();
    }

    internal void Play(long now, bool stoppedDrawing)
    {
        if (!stoppedDrawing) { paused = null; playing = false; return; }
        if (playing) return;
        if (paused == null)
        {
            paused = now;
            pauseSample = Sample("paused", now);
        }
        if (now - paused.Value < 5 * Stopwatch.Frequency) return;
        log ??= Open(); // A game was found before the first picture.
        log.WriteLine(pauseSample);
        Mark("playing", now);
        log.Flush();
        playing = true;
    }

    public void Dispose()
    {
        (log ??= Open()).Dispose();
        process?.Dispose();
    }
}
