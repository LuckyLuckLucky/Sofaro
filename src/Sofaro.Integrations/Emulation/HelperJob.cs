using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Sofaro.Integrations.Emulation;

/// <summary>A helper that Sofaro has started goes when Sofaro goes, also when Sofaro crashes: Windows closes this handle then, and with it the helper. Only the one process that is given
/// here belongs to it, and what that one starts.</summary>
internal sealed class HelperJob : IDisposable
{
    private readonly nint job;

    // Without it everything works too, only a crash would leave the helper behind.
    public HelperJob(Process helper)
    {
        if (!OperatingSystem.IsWindows() || (job = CreateJobObjectW(0, null)) == 0) return;
        const uint withTheHandle = 0x2000;
        var limits = new Limits { Flags = withTheHandle };
        try { if (SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<Limits>())) AssignProcessToJobObject(job, helper.Handle); }
        catch (InvalidOperationException) { } // It has ended already.
    }

    public void Dispose() { if (job != 0) CloseHandle(job); }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint Least, Most;
        public uint Active;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint CreateJobObjectW(nint security, string? name);
    [DllImport("kernel32")] private static extern bool SetInformationJobObject(nint job, int kind, ref Limits limits, int size);
    [DllImport("kernel32")] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
}
