using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Sofaro.Platform.Windows;

// Windows calls a hard disk at the USB port "fixed". But the player can take it away, and whoever holds a folder on it open
// keeps "Safely remove" from working. Known limit: a disk in a Thunderbolt or eSATA case looks like one inside the PC.
[SupportedOSPlatform("windows")]
public static class DriveKind
{
    private const uint QueryProperty = 0x2D1400;
    private const int Firewire = 4, Usb = 7, Card = 12, Memory = 13, Virtual = 14, File = 15; // STORAGE_BUS_TYPE. The last two are disks that are files, which the player can eject.

    // True in doubt: then the folder is only read, never held.
    public static bool CanBeTakenAway(string path)
    {
        if (Path.GetPathRoot(Path.GetFullPath(path)) is not { Length: 3 } root || root[1] != ':') return true;
        // Without any right to read or write: this asks the drive and touches nothing on it. It needs no administrator.
        using var drive = CreateFileW($@"\\.\{root[0]}:", 0, FileShare.ReadWrite, 0, FileMode.Open, 0, 0);
        if (drive.IsInvalid) return true;
        var query = new byte[12]; // The description of the device, in its usual form.
        var answer = new byte[1024];
        if (!DeviceIoControl(drive, QueryProperty, query, query.Length, answer, answer.Length, out int length, 0) || length < 32) return true;
        bool medium = answer[10] != 0;
        return medium || BitConverter.ToInt32(answer, 28) is Firewire or Usb or Card or Memory or Virtual or File;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);
}
