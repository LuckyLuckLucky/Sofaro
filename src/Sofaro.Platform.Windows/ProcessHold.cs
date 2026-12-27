using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>Holds programs still with the state change objects that Windows 11 brought. Windows takes the change back by itself when the last handle to
/// the object is closed, also when Sofaro crashes or is ended. The older way (NtSuspendProcess) would leave the game frozen for ever then.</summary>
public sealed class ProcessHold : IProcessHold
{
    private const int SetInformation = 0x200, SuspendResume = 0x800, QueryLimitedInformation = 0x1000, AllOfIt = 0x1F0001, Suspend = 0, Gone = 87;
    // Sofaro can hang and not crash. Then nobody would let the game go, and the player could not even play on after Alt+Tab.
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(3);
    private readonly Dictionary<ProcessKey, SafeFileHandle> held = []; // Also its lock.
    private readonly Timer guard;
    private long renewed;

    public ProcessHold() => guard = new(_ =>
    {
        lock (held) if (held.Count > 0 && Environment.TickCount64 - renewed > Longest.TotalMilliseconds) LetGo();
    });

    public bool Works { get; } = OperatingSystem.IsWindows() && NativeLibrary.TryLoad("ntdll", out var system) &&
        NativeLibrary.TryGetExport(system, "NtCreateProcessStateChange", out _) && NativeLibrary.TryGetExport(system, "NtChangeProcessState", out _);

    public bool Hold(ProcessKey[] programs)
    {
        if (!Works) return false;
        lock (held)
        {
            renewed = Environment.TickCount64;
            foreach (var gone in held.Keys.Except(programs).ToArray())
            {
                held[gone].Dispose();
                held.Remove(gone);
            }
            foreach (var key in programs)
            {
                if (held.ContainsKey(key)) continue;
                if (key.Pid == Environment.ProcessId || !One(key))
                {
                    LetGo();
                    return false;
                }
            }
            if (held.Count > 0) guard.Change(500, 500);
            return held.Count > 0;
        }
    }

    // False: it runs and cannot be held. With only a part of its programs held a game would hang and not stand still.
    private bool One(ProcessKey key)
    {
        using var process = OpenProcess(SetInformation | SuspendResume | QueryLimitedInformation, false, key.Pid);
        if (process.IsInvalid) return Marshal.GetLastWin32Error() == Gone;
        // The number belongs to another program by now.
        if (!GetProcessTimes(process, out long created, out _, out _, out _) || DateTime.FromFileTimeUtc(created) != key.Created) return true;
        if (NtCreateProcessStateChange(out var change, AllOfIt, 0, process, 0) != 0) return false;
        if (NtChangeProcessState(change, process, Suspend, 0, 0, 0) == 0)
        {
            held[key] = change;
            return true;
        }
        change.Dispose();
        return false;
    }

    public bool Renew()
    {
        lock (held)
        {
            renewed = Environment.TickCount64;
            return held.Count > 0;
        }
    }

    public void Release()
    {
        lock (held) LetGo();
    }

    // Only the handles are closed. That is the same way it goes when Sofaro is ended, so it is the one that is tried every time.
    private void LetGo()
    {
        foreach (var change in held.Values) change.Dispose();
        held.Clear();
        guard.Change(Timeout.Infinite, Timeout.Infinite);
    }

    public void Dispose()
    {
        Release();
        guard.Dispose();
    }

    [DllImport("kernel32", SetLastError = true)] private static extern SafeFileHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetProcessTimes(SafeFileHandle process, out long created, out long ended, out long kernel, out long user);
    [DllImport("ntdll")] private static extern int NtCreateProcessStateChange(out SafeFileHandle change, int access, nint attributes, SafeFileHandle process, long reserved);
    [DllImport("ntdll")] private static extern int NtChangeProcessState(SafeFileHandle change, SafeFileHandle process, int kind, nint more, nint length, long reserved);
}
