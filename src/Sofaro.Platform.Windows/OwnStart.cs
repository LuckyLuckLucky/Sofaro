using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Sofaro.Platform.Windows;

// Starts Sofaro itself once more: for another renderer, as its watcher, or again after a failure.
// Never a game. Those start in WindowsJob, and nothing here ever lies in the job of a game.
internal sealed class OwnStart : IDisposable
{
    private readonly SafeFileHandle process, thread;
    public int Pid { get; }
    public long Created { get; }
    public SafeFileHandle Process => process;
    public bool Runs => WaitForSingleObject(process, 0) == 258; // WAIT_TIMEOUT

    private OwnStart(Made made)
    {
        (process, thread, Pid) = (new(made.Process, true), new(made.Thread, true), made.Pid);
        Created = CreatedAt(process);
    }

    // Asleep: it runs only after Wake. Given: the only handles it gets, and each must be inheritable.
    public static OwnStart Create(string exe, string[] args, bool asleep = false, params SafeHandle[] given)
    {
        const int suspended = 4, extended = 0x80000, handleList = 0x20002;
        var line = new StringBuilder(string.Join(' ', args.Prepend(exe).Select(WindowsJob.Quote)));
        if (line.ToString().Contains('\0')) throw new ArgumentException("NUL in command line");
        nuint size = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        var attributes = Marshal.AllocHGlobal(checked((nint)size));
        var handles = Marshal.AllocHGlobal(Math.Max(1, given.Length) * nint.Size);
        bool ready = false;
        try
        {
            Check(ready = InitializeProcThreadAttributeList(attributes, 1, 0, ref size));
            for (int i = 0; i < given.Length; i++) Marshal.WriteIntPtr(handles, i * nint.Size, given[i].DangerousGetHandle());
            if (given.Length > 0) Check(UpdateProcThreadAttribute(attributes, 0, handleList, handles, given.Length * nint.Size, 0, 0));
            var startup = new Startup { Size = Marshal.SizeOf<Startup>(), Attributes = attributes };
            Check(CreateProcessW(exe, line, 0, 0, given.Length > 0, extended | (asleep ? suspended : 0), 0, null, ref startup, out var made));
            return new(made);
        }
        finally
        {
            if (ready) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(attributes);
            GC.KeepAlive(given);
        }
    }

    // The player is in Sofaro now, so the new one may come to the front.
    public void Wake()
    {
        AllowSetForegroundWindow(Pid);
        if (ResumeThread(thread) == uint.MaxValue) throw new Win32Exception();
    }

    public void ToFront() => AllowSetForegroundWindow(Pid);

    // A copy that a child can inherit. 2 is DUPLICATE_SAME_ACCESS.
    public static SafeFileHandle Inheritable(SafeHandle handle)
    {
        Check(DuplicateHandle(GetCurrentProcess(), handle, GetCurrentProcess(), out var copy, 0, true, 2));
        return copy;
    }

    public static SafeFileHandle InheritableSelf()
    {
        using var own = new SafeFileHandle(GetCurrentProcess(), false);
        return Inheritable(own);
    }

    // 0 when it cannot be read.
    public static long CreatedAt(SafeHandle process) => GetProcessTimes(process, out long created, out _, out _, out _) ? created : 0;

    public void Dispose()
    {
        thread.Dispose();
        process.Dispose();
    }

    private static void Check(bool success)
    {
        if (!success) throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Startup
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedData, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Made
    {
        public nint Process, Thread;
        public int Pid, ThreadId;
    }

    [DllImport("kernel32")] private static extern nint GetCurrentProcess();
    [DllImport("user32")] private static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("kernel32")] private static extern uint WaitForSingleObject(SafeFileHandle handle, uint ms);
    [DllImport("kernel32", SetLastError = true)] private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool DuplicateHandle(nint from, SafeHandle handle, nint to, out SafeFileHandle copy, uint access, bool inherit, uint options);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetProcessTimes(SafeHandle process, out long created, out long ended, out long kernel, out long user);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, int flags, nint attribute, nint value, nint size, nint previous, nint returned);
    [DllImport("kernel32")] private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string exe, StringBuilder line, nint processSecurity, nint threadSecurity, bool inherit,
        int flags, nint environment, string? folder, ref Startup startup, out Made made);
}
