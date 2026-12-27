using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Sofaro.Platform.Windows;

public static class RealFolder
{
    public static string Of(string folder) => FolderPath.Real(folder);
}

/// <summary>Windows reports the real image path, so a folder typed through a junction or subst drive needs its real form too.</summary>
internal static class FolderPath
{
    /// <summary>The folder behind junctions, links, subst drives and short names. The full path if it cannot be opened.</summary>
    public static string Real(string fullPath)
    {
        const int shareAll = 7, openExisting = 3, backupSemantics = 0x02000000; // required to open a folder
        using var folder = CreateFileW(fullPath, 0, shareAll, 0, openExisting, backupSemantics, 0);
        if (folder.IsInvalid) return fullPath;
        var path = new StringBuilder(32768);
        var length = GetFinalPathNameByHandleW(folder, path, path.Capacity, 0);
        if (length == 0 || length >= path.Capacity) return fullPath;
        var real = path.ToString();
        return real.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + real[8..] :
            real.StartsWith(@"\\?\", StringComparison.Ordinal) ? real[4..] : real;
    }

    /// <summary>A program started through a short (8.3) path keeps it in its image path. GetFullPath expands it.</summary>
    public static string Long(string path) =>
        path.Contains('~') && Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path;

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, int access, int share, nint security, int creation, int flags, nint template);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, int length, int flags);
}
