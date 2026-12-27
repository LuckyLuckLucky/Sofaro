using System.Diagnostics;

namespace Sofaro.Platform.Windows;

public static class RunningPrograms
{
    // Every program with its name, and its real path where Windows tells it. Elevated and protected ones only have a name.
    public static (string Name, string? Path)[] List()
    {
        List<(string, string?)> found = [];
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                string name;
                try { name = process.ProcessName; }
                catch (InvalidOperationException) { continue; } // It has just ended.
                using var open = process.Id > 4 ? GameProcess.Open(process.Id, limitedOnly: true) : null;
                found.Add((name, open?.Image()));
            }
        }
        return [.. found];
    }
}
