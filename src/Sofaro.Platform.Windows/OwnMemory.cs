using System.Runtime.InteropServices;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// Nothing that is in use is freed. The heaps give back what they only keep in reserve, those of Godot and of the graphics driver too, and so does .NET.
// The rest Windows may take for others, and what Sofaro touches again comes back by itself.
// If Windows refuses, everything stays as it was.
public sealed class OwnMemory : IOwnMemory
{
    private const int MemoryPriority = 0; // ProcessMemoryPriority
    private const uint VeryLow = 1, Normal = 5;
    private const int HeapOptimizeResources = 3; // Since Windows 8.1.

    public void Release()
    {
        SetPriority(VeryLow);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var all = new Heaps { Version = 1 };
        HeapSetInformation(0, HeapOptimizeResources, in all, Marshal.SizeOf<Heaps>()); // 0: every heap of the process.
        K32EmptyWorkingSet(GetCurrentProcess());
    }

    public void Usual() => SetPriority(Normal);

    // For measuring. The same numbers as Process.PrivateMemorySize64 and WorkingSet64, but those ask Windows about every program
    // that runs: 4 ms each time, and a start is marked a dozen times.
    public static (long Private, long InRam) Used()
    {
        var counters = new Counters { Size = Marshal.SizeOf<Counters>() };
        return K32GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Size) ? ((long)counters.Private, (long)counters.InRam) : (0, 0);
    }

    internal static uint Priority => GetProcessInformation(GetCurrentProcess(), MemoryPriority, out uint priority, sizeof(uint)) ? priority : 0;

    private static void SetPriority(uint priority) => SetProcessInformation(GetCurrentProcess(), MemoryPriority, in priority, sizeof(uint));

    [DllImport("kernel32")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32")] private static extern bool K32EmptyWorkingSet(nint process);
    [DllImport("kernel32")] private static extern bool K32GetProcessMemoryInfo(nint process, ref Counters counters, int size);
    [DllImport("kernel32")] private static extern bool SetProcessInformation(nint process, int kind, in uint value, int size);
    [DllImport("kernel32")] private static extern bool GetProcessInformation(nint process, int kind, out uint value, int size);

    [DllImport("kernel32")] private static extern bool HeapSetInformation(nint heap, int kind, in Heaps value, nint size);

    // HEAP_OPTIMIZE_RESOURCES_INFORMATION
    [StructLayout(LayoutKind.Sequential)]
    private struct Heaps { public uint Version, Flags; }

    // PROCESS_MEMORY_COUNTERS_EX
    [StructLayout(LayoutKind.Sequential)]
    private struct Counters
    {
        public int Size, Faults;
        public nuint MostInRam, InRam, MostPaged, Paged, MostNonPaged, NonPaged, PageFile, MostPageFile, Private;
    }
}
