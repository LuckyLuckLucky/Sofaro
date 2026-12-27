using System.Globalization;
using System.Text;

namespace Sofaro.Core;

/// <summary>The messages of Sofaro in a file that never grows large: at a limit it begins a new one, and only the last ones stay. Every start begins a new one
/// too, so the run before a problem can still be read. From any thread. Nothing that goes wrong here ever stops anybody.</summary>
public sealed class LogFile : IDisposable
{
    public const long Limit = 2 << 20;
    public const int Kept = 3; // With the one that is being written.
    private const int Longest = 4000; // Letters of one message.
    private const string First = "sofaro.log";
    // The last line of a run that ended as it should. When the engine or Windows cuts a run off, nobody can write anything, so what is missing says it.
    private const string Good = "Sofaro has ended.";
    public const string CutOff = "The run before did not end properly: Sofaro crashed, was ended from outside, or the PC went off.";

    private readonly Lock sync = new();
    private readonly string folder;
    private readonly long limit;
    private readonly TimeProvider clock;
    private FileStream? file;
    private string last = "";
    private int again;
    private bool closed;

    public LogFile(string folder, long limit = Limit, TimeProvider? clock = null)
    {
        (this.folder, this.limit, this.clock) = (folder, limit, clock ?? TimeProvider.System);
        lock (sync)
        {
            bool cut = WasCutOff(Name(folder, 0));
            Begin();
            if (cut) Line(CutOff);
        }
    }

    private static bool WasCutOff(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            // Another Sofaro that still runs holds it, and that one was not cut off.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            file.Position = Math.Max(0, file.Length - 200);
            return !new StreamReader(file).ReadToEnd().TrimEnd().EndsWith(Good, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    // The newest first. For the report.
    public static string[] Files(string folder) => [.. Enumerable.Range(0, Kept).Select(number => Name(folder, number)).Where(File.Exists)];
    private static string Name(string folder, int number) => Path.Combine(folder, number == 0 ? First : $"sofaro.{number}.log");

    // The same message again and again is counted and stands there once: an error in every picture would fill all files within minutes and push out its cause.
    public void Write(string message)
    {
        var text = message.TrimEnd();
        if (text.Length == 0) return;
        if (text.Length > Longest) text = text[..Longest] + "…";
        lock (sync)
        {
            if (closed) return;
            if (text == last)
            {
                // Now and then a sign that it still goes on: at 10, 100, 1000.
                if (++again is 10 or 100 or 1000 || again % 10_000 == 0) Line($"(the same {again} times more)");
                return;
            }
            Repeated();
            last = text;
            Line(text);
        }
    }

    private void Repeated()
    {
        if (again > 0 && !(again is 10 or 100 or 1000 || again % 10_000 == 0)) Line($"(the same {again} times more)");
        again = 0;
    }

    private void Line(string text)
    {
        var line = Encoding.UTF8.GetBytes($"{clock.GetLocalNow().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} {text}\n");
        try
        {
            if (file != null && file.Length + line.Length > limit) Begin();
            // Straight to Windows, without a buffer of our own: the last message before a crash is the one that counts.
            file?.Write(line);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException) { file = null; } // A full disk, or a drive that is gone.
    }

    private void Begin()
    {
        try
        {
            file?.Dispose();
            file = null;
            Directory.CreateDirectory(folder);
            // One that a second Sofaro still writes cannot be moved. Then this one goes on without a file, and nothing of the other is lost.
            for (int number = Kept - 1; number > 0; number--)
                if (File.Exists(Name(folder, number - 1))) File.Move(Name(folder, number - 1), Name(folder, number), true);
            file = new(Name(folder, 0), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (closed) return;
            Repeated();
            Line(Good);
            closed = true;
            file?.Dispose();
        }
    }
}
