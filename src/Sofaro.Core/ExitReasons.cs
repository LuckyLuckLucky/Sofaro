using System.ComponentModel;

namespace Sofaro.Core;

// Plain sentences for the player. The text of the system belongs in the log: it is technical and in the language of Windows.
public static class ExitReasons
{
    // Null: a normal end, or nobody knows. Some games end normally with another number than 0, so ask only when a game
    // closed right after its start.
    public static string? Of(int? code) => unchecked((uint?)code) switch
    {
        null or 0 => null,
        0xC0000135 => "A file (DLL) that the game needs is missing. Often it belongs to the Microsoft Visual C++ runtime.",
        0xC0000139 => "A runtime on this PC is too old for the game. Often it is the Microsoft Visual C++ runtime.",
        0xC000007B => "The game and a file (DLL) it needs do not fit together: one is 32 bit, the other 64 bit.",
        // Errors of Windows are known by their hexadecimal number.
        >= 0x80000000 and var error => $"The game ended with error 0x{error:X8}.",
        _ => $"The game ended with code {code}."
    };

    // The error of a start. The tracker wraps the real one.
    public static string NotStarted(Exception error) => (error is IOException { InnerException: { } inner } ? inner : error) switch
    {
        Win32Exception { NativeErrorCode: 2 or 3 } or FileNotFoundException or DirectoryNotFoundException =>
            "The program of this game was not found. It may have been moved or deleted.",
        Win32Exception { NativeErrorCode: 740 } => "This game demands administrator rights. Sofaro runs without them and cannot start it.",
        Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException =>
            "Windows does not allow Sofaro to start this game. The file may be blocked or belong to another user.",
        Win32Exception other => $"Windows could not start this game (error {other.NativeErrorCode}).",
        ArgumentException => "The program or the folder of this game is not set correctly.",
        _ => "Windows could not start this game."
    };
}
