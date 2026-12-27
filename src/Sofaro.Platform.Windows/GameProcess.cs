using Microsoft.Win32.SafeHandles;
using Sofaro.Core;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Sofaro.Platform.Windows;

internal sealed class GameProcess : IDisposable
{
    private const int QueryLimitedInformation = 0x1000, Synchronize = 0x100000;
    private readonly SafeFileHandle handle;
    private readonly bool canWait;
    public ProcessKey Key { get; }

    private GameProcess(int pid, SafeFileHandle handle, bool canWait, long created)
    {
        this.handle = handle;
        this.canWait = canWait;
        Key = new(pid, DateTime.FromFileTimeUtc(created));
    }

    public static GameProcess Own(int pid, SafeFileHandle handle)
    {
        if (GetProcessTimes(handle, out var created, out _, out _, out _))
            return new(pid, handle, true, created);
        var error = new Win32Exception();
        handle.Dispose();
        throw error;
    }

    public static GameProcess? Open(int pid, bool limitedOnly = false)
    {
        var access = limitedOnly ? QueryLimitedInformation : QueryLimitedInformation | Synchronize;
        var handle = OpenProcess(access, false, pid);
        if (handle.IsInvalid && !limitedOnly)
        {
            handle.Dispose();
            return Open(pid, limitedOnly: true);
        }
        if (!handle.IsInvalid && GetProcessTimes(handle, out var created, out _, out _, out _))
            return new(pid, handle, !limitedOnly, created);
        handle.Dispose();
        return null;
    }

    public string? Image()
    {
        var length = 512;
        var path = new StringBuilder(length);
        if (QueryFullProcessImageNameW(handle, 0, path, ref length)) return FolderPath.Long(path.ToString());
        if (Marshal.GetLastWin32Error() != 122) return null; // ERROR_INSUFFICIENT_BUFFER
        length = 32768;
        path.EnsureCapacity(length);
        return QueryFullProcessImageNameW(handle, 0, path, ref length) ? FolderPath.Long(path.ToString()) : null;
    }

    // How it was started. Null when Windows does not tell.
    public string? CommandLine()
    {
        const int commandLine = 60, tooSmall = unchecked((int)0xC0000004); // ProcessCommandLineInformation, STATUS_INFO_LENGTH_MISMATCH
        NtQueryInformationProcess(handle, commandLine, 0, 0, out var size);
        for (var tries = 0; tries < 3 && size > 0; tries++)
        {
            var text = Marshal.AllocHGlobal(size);
            try
            {
                var state = NtQueryInformationProcess(handle, commandLine, text, size, out var needed);
                // A UNICODE_STRING: the length in bytes, then the address, which lies in the same block.
                if (state == 0) return Marshal.ReadIntPtr(text, IntPtr.Size) is var start && start == 0 ? "" : Marshal.PtrToStringUni(start, (ushort)Marshal.ReadInt16(text) / 2);
                if (state != tooSmall) return null;
                size = needed;
            }
            finally { Marshal.FreeHGlobal(text); }
        }
        return null;
    }

    public bool In(WindowsJob job) => job.Contains(handle);

    public GameEnd? End()
    {
        if (canWait)
        {
            var result = WaitForSingleObject(handle, 0);
            if (result == 258) return null;
            if (result != 0) throw new Win32Exception();
        }
        // STILL_ACTIVE (259) is also a valid final code. Query the time before reading the code.
        var timed = GetProcessTimes(handle, out var created, out var end, out _, out _) && end > 0;
        if (!canWait && (!timed || end < created || end > DateTime.UtcNow.ToFileTimeUtc())) return null;
        int? code = GetExitCodeProcess(handle, out var value) ? value : null;
        return timed ? new(DateTime.FromFileTimeUtc(end), code) : new(DateTimeOffset.UtcNow, code, Estimated: true);
    }

    public static IEnumerable<(int Pid, int Parent)> Snapshot()
    {
        const uint processes = 2; // TH32CS_SNAPPROCESS
        using var snapshot = CreateToolhelp32Snapshot(processes, 0);
        if (snapshot.IsInvalid) throw new Win32Exception();
        var entry = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
        if (Process32FirstW(snapshot, ref entry))
        {
            do { yield return (entry.Pid, entry.Parent); }
            while (Process32NextW(snapshot, ref entry));
        }
        if (Marshal.GetLastWin32Error() != 18) throw new Win32Exception(); // ERROR_NO_MORE_FILES
    }

    public void Dispose() => handle.Dispose();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public int Size, Usage, Pid;
        public nuint DefaultHeap;
        public int Module, Threads, Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Image;
    }

    [DllImport("ntdll")]
    private static extern int NtQueryInformationProcess(SafeFileHandle process, int kind, nint data, int size, out int needed);
    [DllImport("kernel32", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, int pid);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32", SetLastError = true)]
    private static extern SafeFileHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeFileHandle handle, int flags, StringBuilder path, ref int length);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeFileHandle process, out int code);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetProcessTimes(SafeFileHandle process, out long created, out long ended, out long kernel, out long user);
    [DllImport("kernel32", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeFileHandle handle, uint timeout);
}
