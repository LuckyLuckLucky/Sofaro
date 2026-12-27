using Sofaro.Core;
using Sofaro.Integrations.Emulation;

namespace Sofaro.Integrations.Local;

/// <summary>What the player sees while they choose a folder with games. It only reads.</summary>
public static class FolderLooks
{
    // Everything of Windows and of all programs lies in them.
    private static readonly string[] Large = ["Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users"];

    public static FolderLook At(string? folder, string[] drives, EmulationData data)
    {
        if (folder == null) return new(null, [.. drives.Select(drive => (drive, drive))]);
        (string, string)[] inner;
        try
        {
            // Hidden folders and links are left out: a link can lead back up for ever.
            inner = [.. new DirectoryInfo(folder).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint, IgnoreInaccessible = false })
                .Select(one => (one.Name, one.FullName)).OrderBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(folder, [], FolderKind.Unread); }
        // Each folder in it would be a game.
        bool top = Path.GetDirectoryName(folder) is not { } above, large = !top && Path.GetPathRoot(folder) == Path.GetDirectoryName(folder) && Large.Contains(Path.GetFileName(folder), StringComparer.OrdinalIgnoreCase)
            || string.Equals(folder, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase);
        if (top || large) return new(folder, inner, FolderKind.TooMuch);
        int consoles = inner.Count(one => data.System(one.Item1) != null);
        // A folder with many PC games can hold one of a console too. Both are found, this only says what it is above all.
        return consoles > 0 && consoles * 2 >= inner.Length ? new(folder, inner, FolderKind.OldGames, consoles) : data.System(Path.GetFileName(folder)) != null ? new(folder, inner, FolderKind.OneConsole)
            : inner.Length == 0 ? new(folder, inner) : new(folder, inner, FolderKind.Pc, inner.Length);
    }
}
