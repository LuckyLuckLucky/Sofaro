using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// Sleep, restart and shut down as the signed-in user, never forced: another program with unsaved work
// can hold Windows up, and Windows then asks the player itself.
public sealed class WindowsPower : IPower
{
    // Each returns 0 or the Windows error. The only way to the real calls, so tests can stand in between.
    internal interface ICalls
    {
        int AllowShutdown();
        int Suspend();
        int Exit(uint flags, uint reason);
    }

    // EWX_POWEROFF is a full shutdown. The faster hybrid one leaves the Windows drive locked for the second system.
    private const uint Reboot = 2, PowerOff = 8;
    // SHTDN_REASON_FLAG_PLANNED and SHTDN_REASON_MAJOR_APPLICATION. Zero would be logged as an unplanned one.
    private const uint Planned = 0x80040000;

    private readonly ICalls calls;

    public WindowsPower() : this(new Native()) { }
    internal WindowsPower(ICalls calls) => this.calls = calls;

    // For sleep this returns after the PC woke up again.
    public string? Request(PowerAction action)
    {
        int error = calls.AllowShutdown();
        if (error == 0)
            error = action switch
            {
                PowerAction.Sleep => calls.Suspend(),
                PowerAction.Restart => calls.Exit(Reboot, Planned),
                _ => calls.Exit(PowerOff, Planned)
            };
        return error == 0 ? null : $"Windows refused ({error}): {new Win32Exception(error).Message}";
    }

    private sealed class Native : ICalls
    {
        // Every signed-in user has this right. It only has to be switched on. No administrator is needed.
        public int AllowShutdown()
        {
            const uint adjust = 0x20, query = 8, enabled = 2;
            if (!OpenProcessToken(GetCurrentProcess(), adjust | query, out var token)) return Error();
            using (token)
            {
                if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var id)) return Error();
                var right = new Privilege { Count = 1, Id = id, Attributes = enabled };
                // Succeeds even if the user does not have the right. The error code then says so.
                return AdjustTokenPrivileges(token, false, in right, 0, 0, 0) ? Marshal.GetLastWin32Error() : Error();
            }
        }

        // No hibernation, and everything that may wake the PC still can. The second value has no effect.
        public int Suspend() => SetSuspendState(false, false, false) ? 0 : Error();

        public int Exit(uint flags, uint reason) => ExitWindowsEx(flags, reason) ? 0 : Error();

        // A failure without a code must not look like success. 31 is ERROR_GEN_FAILURE.
        private static int Error() => Marshal.GetLastWin32Error() is var error and not 0 ? error : 31;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct Privilege
        {
            public uint Count;
            public long Id;
            public uint Attributes;
        }

        [DllImport("kernel32")] private static extern nint GetCurrentProcess();
        [DllImport("advapi32", SetLastError = true)]
        private static extern bool OpenProcessToken(nint process, uint access, out SafeFileHandle token);
        [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LookupPrivilegeValueW(string? system, string name, out long id);
        [DllImport("advapi32", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(SafeFileHandle token, bool disableAll, in Privilege state, int size, nint previous, nint needed);
        [DllImport("powrprof", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate,
            [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool noWakeEvents);
        [DllImport("user32", SetLastError = true)]
        private static extern bool ExitWindowsEx(uint flags, uint reason);
    }
}
