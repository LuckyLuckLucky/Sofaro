using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>Keeps the PC and the picture on while a game runs or somebody uses Sofaro. Windows does not count a controller everywhere.</summary>
// A power request and not SetThreadExecutionState: it belongs to no thread, and "powercfg /requests" shows the reason.
// Windows ends it by itself when Sofaro is killed, and when the player sends the PC to sleep.
public sealed class StayAwake : IDisposable
{
    // The values of POWER_REQUEST_TYPE. The display alone does not keep the PC awake.
    internal enum Need { Display = 0, System = 1 }

    // The only way to the real calls, so tests can stand in between.
    internal interface ICalls : IDisposable
    {
        bool Set(Need need);
        bool Clear(Need need);
    }

    private readonly Func<ICalls?> open;
    private readonly Stack<Need> held = new();
    private ICalls? calls;
    private bool wanted, disposed;

    // Elsewhere there is nothing to ask, and Sofaro runs all the same.
    public StayAwake() : this(OperatingSystem.IsWindows() ? Native.Open : () => null) { }
    internal StayAwake(Func<ICalls?> open) => this.open = open;

    public bool Held => held.Count > 0;

    // Call it every frame. A question that nobody answers does not count, or the PC would stay on all night.
    // Used: a press not long ago, or a trailer that plays.
    public void Follow(LaunchState state, bool used = false) => Keep(used || state is LaunchState.Launching or LaunchState.Running or LaunchState.Recovered);

    // One try each time. A refusal is no reason to stop a game.
    private void Keep(bool on)
    {
        if (disposed || on == wanted) return;
        wanted = on;
        if (on)
        {
            calls ??= open();
            foreach (var need in new[] { Need.System, Need.Display })
                if (calls?.Set(need) == true) held.Push(need);
        }
        else while (held.TryPop(out var need)) calls!.Clear(need);
    }

    public void Dispose()
    {
        Keep(false);
        disposed = true;
        calls?.Dispose();
        calls = null;
    }

    private sealed class Native(SafeFileHandle request) : ICalls
    {
        public static ICalls? Open()
        {
            var text = Marshal.StringToHGlobalUni("Sofaro is in use");
            try
            {
                var reason = new Reason { Flags = 1, Text = text }; // POWER_REQUEST_CONTEXT_SIMPLE_STRING, version 0
                var request = PowerCreateRequest(in reason);
                if (!request.IsInvalid) return new Native(request);
                request.Dispose();
                return null;
            }
            finally { Marshal.FreeHGlobal(text); }
        }

        public bool Set(Need need) => PowerSetRequest(request, need);
        public bool Clear(Need need) => PowerClearRequest(request, need);
        public void Dispose() => request.Dispose();

        // REASON_CONTEXT. The rest is the longer half of its union, which stays empty.
        [StructLayout(LayoutKind.Sequential)]
        private struct Reason
        {
            public uint Version, Flags;
            public nint Text;
            public uint Id, Count;
            public nint Strings;
        }

        [DllImport("kernel32", SetLastError = true)] private static extern SafeFileHandle PowerCreateRequest(in Reason reason);
        [DllImport("kernel32", SetLastError = true)] private static extern bool PowerSetRequest(SafeFileHandle request, Need need);
        [DllImport("kernel32", SetLastError = true)] private static extern bool PowerClearRequest(SafeFileHandle request, Need need);
    }
}
