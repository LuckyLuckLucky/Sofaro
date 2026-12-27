using Godot;
using System.Diagnostics;

namespace Sofaro.Shell;

// What a test run writes down. Without --probe nothing is open.
internal sealed class Traces(Desk desk) : IDisposable
{
    private StreamWriter? switches, screens;
    private string? traced;
    internal string? Shown; // The last line about what details really showed.

    internal bool On => switches != null;

    internal void Open()
    {
        switches = new(Path.Combine(desk.Folder, "switch.csv")) { AutoFlush = true };
        switches.WriteLine($"Qpc,Event,Detail,{Stopwatch.Frequency}");
        screens = new(Path.Combine(desk.Folder, "screen.csv")) { AutoFlush = true };
    }

    internal void Switch(string name, string detail = "", long? at = null) =>
        switches?.WriteLine($"{at ?? Stopwatch.GetTimestamp()},{name},{detail}");

    // What this picture really shows: selection, title and case must belong to the same game.
    internal void Details(string? title, long now)
    {
        if (switches == null || desk.Screen != Core.AppScreen.Details || desk.Displayed == null) return;
        var content = $"{desk.Displayed.Game}|{title}|{desk.Row.Caption}";
        if (content != Shown) Switch("shown", Shown = content, now);
    }

    // screen.csv has one line per change: QPC, screen, detail.
    internal void Screen(string line)
    {
        if (screens == null || line == traced) return;
        traced = line;
        screens.WriteLine($"{Stopwatch.GetTimestamp()},{line}");
    }

    internal void Display(string line) =>
        File.AppendAllText(Path.Combine(desk.Folder, "display.log"), $"{Stopwatch.GetTimestamp()} {line}\n");

    internal void Gap(string name, ref long last, long now)
    {
        if (last != 0 && Stopwatch.GetElapsedTime(last, now).TotalMilliseconds > 250)
            Display($"{name} gap {Stopwatch.GetElapsedTime(last, now).TotalMilliseconds:F1} ms since {last}");
        last = now;
    }

    internal static (long, long, long) GpuMemory() => (
        (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TextureMemUsed),
        (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.BufferMemUsed),
        (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed));

    public void Dispose()
    {
        switches?.Dispose();
        screens?.Dispose();
    }
}
