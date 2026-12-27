using System.Runtime.InteropServices;

namespace Sofaro.Platform.Windows;

/// <summary>Ends Sofaro after everything is saved and closed.</summary>
// Godot 4.8 takes its C# side down while the finalizer thread of .NET may still give objects back to it. That crashed Sofaro
// once at its end (0xc0000005, Godot issue 119984, open). Firefox and Unity's player end themselves in this way too.
public static class OwnEnd
{
    // The normal way through ExitProcess would still run the end of every DLL, with all other threads already gone.
    // Nothing after this line runs. Whatever is not on the disk is lost.
    public static void Now(int code) => TerminateProcess(GetCurrentProcess(), (uint)code);

    // The way for the editor, where Godot has to end by itself: the finalizers run while Godot is still whole. False: not all of them did.
    public static bool Finalizers(TimeSpan most) => Task.Run(() =>
    {
        for (int round = 0; round < 2; round++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }).Wait(most);

    [DllImport("kernel32")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32")] private static extern bool TerminateProcess(nint process, uint code);
}
