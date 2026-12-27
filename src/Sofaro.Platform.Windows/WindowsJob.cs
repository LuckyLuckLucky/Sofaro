using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>One unnamed job per launch. Closing it only releases our handles.</summary>
internal sealed class WindowsJob : IDisposable
{
    private readonly SafeFileHandle job = CreateJobObjectW(0, null);
    private readonly SafeFileHandle? port;
    private const int JobObjectAssociateCompletionPortInformation = 7, JobObjectBasicProcessIdList = 3;

    public WindowsJob(bool notifications)
    {
        Check(!job.IsInvalid);
        if (!notifications) return;
        try
        {
            port = CreateIoCompletionPort(-1, 0, 0, 1);
            Check(!port.IsInvalid);
            var target = new Association { Key = 1, Port = port.DangerousGetHandle() };
            Check(SetInformationJobObject(job, JobObjectAssociateCompletionPortInformation, ref target,
                Marshal.SizeOf<Association>()));
        }
        catch { Dispose(); throw; }
    }

    public bool Drain(out bool exit)
    {
        exit = false;
        if (port == null) return false;
        var changed = false;
        while (GetQueuedCompletionStatus(port, out var message, out _, out _, 0))
        {
            changed = true;
            exit |= message is 4 or 7 or 8; // active zero, exit, abnormal exit
        }
        if (Marshal.GetLastWin32Error() != 258) throw new Win32Exception(); // WAIT_TIMEOUT
        return changed;
    }

    public int[] ProcessIds()
    {
        for (var capacity = 32; ; capacity = checked(capacity * 2))
        {
            var bytes = checked(8 + capacity * IntPtr.Size);
            var list = Marshal.AllocHGlobal(bytes);
            try
            {
                if (!QueryInformationJobObject(job, JobObjectBasicProcessIdList, list, bytes, 0))
                {
                    if (Marshal.GetLastWin32Error() == 234) continue; // ERROR_MORE_DATA
                    throw new Win32Exception();
                }
                var count = Marshal.ReadInt32(list, 4);
                if (Marshal.ReadInt32(list) > count) continue;
                var ids = new int[count];
                for (var i = 0; i < count; i++) ids[i] = (int)Marshal.ReadIntPtr(list, 8 + i * IntPtr.Size);
                return ids;
            }
            finally { Marshal.FreeHGlobal(list); }
        }
    }

    public bool Contains(SafeFileHandle process)
    {
        Check(IsProcessInJob(process, job, out var inside));
        return inside;
    }

    // PROC_THREAD_ATTRIBUTE_JOB_LIST makes assignment part of creation. An assignment error
    // fails CreateProcess itself, so no unassigned suspended process needs to be terminated.
    public ProcessInfo CreateSuspended(Game game)
    {
        const int createSuspended = 4, extendedStartupInfoPresent = 0x80000, unicodeEnvironment = 0x400;
        const int jobList = 0x2000D;
        var exe = Path.GetFullPath(game.Executable);
        var command = new StringBuilder(string.Join(' ', game.Arguments.Select(Argument).Prepend(Quote(exe))));
        if (command.ToString().Contains('\0')) throw new ArgumentException("NUL in command line");

        nuint size = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        if (size == 0) throw new Win32Exception();
        var attributes = Marshal.AllocHGlobal(checked((nint)size));
        var initialized = false;
        var handles = Marshal.AllocHGlobal(IntPtr.Size);
        // Null: the game gets those of Sofaro.
        nint environment = game.Variables is { Length: > 0 } added ? Marshal.StringToHGlobalUni(Block(Environment.GetEnvironmentVariables(), added)) : 0;
        try
        {
            initialized = InitializeProcThreadAttributeList(attributes, 1, 0, ref size);
            Check(initialized);
            Marshal.WriteIntPtr(handles, job.DangerousGetHandle());
            Check(UpdateProcThreadAttribute(attributes, 0, jobList, handles, IntPtr.Size, 0, 0));
            var startup = new StartupInfoEx { Size = Marshal.SizeOf<StartupInfoEx>(), Attributes = attributes };
            Check(CreateProcessW(exe, command, 0, 0, false, createSuspended | extendedStartupInfoPresent | (environment == 0 ? 0 : unicodeEnvironment),
                environment, Path.GetDirectoryName(exe), ref startup, out var made));
            return made;
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(environment);
            GC.KeepAlive(job);
        }
    }

    // As Windows wants it: "NAME=value" one after the other in the order of the names, each closed by a zero and all by one more. The last
    // zero comes with the end of the string.
    internal static string Block(System.Collections.IDictionary own, (string Name, string Value)[] added)
    {
        var all = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry one in own) all[(string)one.Key] = (string?)one.Value ?? "";
        foreach (var (name, value) in added) all[name] = value;
        return string.Concat(all.Select(one => $"{one.Key}={one.Value}\0"));
    }

    public static SafeFileHandle Resume(ProcessInfo made)
    {
        var owned = new SafeFileHandle(made.Process, ownsHandle: true);
        using var thread = new SafeFileHandle(made.Thread, ownsHandle: true);
        if (ResumeThread(made.Thread) == uint.MaxValue)
        {
            var error = new Win32Exception();
            TerminateProcess(made.Process, 1);
            owned.Dispose();
            throw error;
        }
        return owned;
    }

    // Quotes only where they are needed: many old games read the line themselves and do not know "-windowed" with them.
    internal static string Argument(string value) => value.Length == 0 || value.AsSpan().IndexOfAny(" \t\n\v\"") >= 0 ? Quote(value) : value;

    internal static string Quote(string value)
    {
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    public void Dispose()
    {
        job.Dispose();
        port?.Dispose();
    }

    private static void Check(bool success)
    {
        if (!success) throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Association { public nint Key, Port; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedData, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInfo
    {
        public nint Process, Thread;
        public int Pid, ThreadId;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint security, string? name);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref Association target, int size);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, nint list, int size, nint returned);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool IsProcessInJob(SafeFileHandle process, SafeFileHandle job, out bool inside);
    [DllImport("kernel32", SetLastError = true)]
    private static extern SafeFileHandle CreateIoCompletionPort(nint file, nint existing, nint key, uint threads);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetQueuedCompletionStatus(SafeFileHandle port, out uint message, out nint key, out nint data, uint timeout);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, int flags, nint attribute, nint value, nint size, nint previous, nint returned);
    [DllImport("kernel32")]
    private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string exe, StringBuilder line, nint processSecurity, nint threadSecurity, bool inherit,
        int flags, nint environment, string? folder, ref StartupInfoEx startup, out ProcessInfo made);
    [DllImport("kernel32", SetLastError = true)]
    private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool TerminateProcess(nint process, uint code);
}
