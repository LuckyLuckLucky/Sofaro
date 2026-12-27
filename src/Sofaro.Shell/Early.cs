using System.Runtime.CompilerServices;
using Sofaro.Storage;

namespace Sofaro.Shell;

// What can begin before the first scene is there: Godot loads this assembly, and only then the scene with its node.
internal static class Early
{
#pragma warning disable CA2255 // Meant for programs and not for libraries. This is the program, only Godot starts it as a library.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Begin() => Task.Run(LibraryFile.Warm);
}
