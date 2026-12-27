using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace Sofaro.Platform.Windows;

/// <summary>Moves something into the recycle bin of Windows. Where Windows would delete it for good instead, nothing happens: on a drive without a recycle
/// bin, when the player has switched it off, and when it is too large for it.</summary>
[SupportedOSPlatform("windows")]
public static partial class RecycleBin
{
    private const uint Delete = 3;
    // Can be taken back, asks nothing, shows nothing.
    private const ushort Quietly = 0x40 | 0x10 | 0x4 | 0x400;

    // True: it is in the recycle bin now. Bytes: how much goes there in all.
    public static bool Take(string path, long bytes)
    {
        path = Path.GetFullPath(path);
        if (!Path.Exists(path) || !Takes(path, bytes)) return false;
        // The list ends with a second zero.
        var work = new Operation { Kind = Delete, From = Marshal.StringToHGlobalUni(path + '\0'), Flags = Quietly };
        try { return SHFileOperation(ref work) == 0 && work.Stopped == 0 && !Path.Exists(path); }
        finally { Marshal.FreeHGlobal(work.From); }
    }

    // What Windows itself looks at before it deletes for good.
    internal static bool Takes(string path, long bytes)
    {
        // Older programs cannot name a longer path, and Windows deletes such a file.
        if (path.Length >= 259 || Path.GetPathRoot(path) is not { Length: 3 } root || new DriveInfo(root).DriveType != DriveType.Fixed) return false;
        var volume = new StringBuilder(60);
        if (!GetVolumeNameForVolumeMountPoint(root, volume, volume.Capacity)) return false;
        int open = volume.ToString().IndexOf('{'), close = volume.ToString().IndexOf('}');
        if (open < 0 || close < open) return false;
        using var policy = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer");
        if (policy?.GetValue("NoRecycleFiles") is int and not 0) return false;
        using var bin = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volume.ToString()[open..(close + 1)]}");
        // Without its size nobody knows whether Windows would delete.
        return bin?.GetValue("NukeOnDelete") is not (int and not 0) && bin?.GetValue("MaxCapacity") is int most && bytes < (long)most << 20;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Operation
    {
        public nint Window;
        public uint Kind;
        public nint From, To;
        public ushort Flags;
        public int Stopped;
        public nint Names, Title;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")] private static partial int SHFileOperation(ref Operation work);
    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetVolumeNameForVolumeMountPoint(string mount, StringBuilder volume, int length);
}
