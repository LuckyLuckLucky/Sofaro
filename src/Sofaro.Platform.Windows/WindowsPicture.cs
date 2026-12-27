using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Sofaro.Platform.Windows;

// Reads a picture with what Windows brings along (GDI+). Only for one that Godot refuses: its reader gives up at a small fault in a JPEG that
// every browser forgives, and nine pictures in the models of Lumen have one. Any thread may ask.
public static class WindowsPicture
{
    private const int LongestSide = 6000, ReadOnly = 1, Argb = 0x26200A;
    private static readonly Lazy<bool> ready = new(() => GdiplusStartup(out _, new StartupInput { Version = 1 }, 0) == 0);

    internal static bool Ready => ready.Value;

    // Four bytes for each point: red, green, blue, opacity. Null: Windows cannot read it either.
    [SupportedOSPlatform("windows")]
    public static (int Width, int Height, byte[] Points)? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || !ready.Value) return null;
        nint stream = SHCreateMemStream(data.ToArray(), data.Length), bitmap = 0;
        if (stream == 0) return null;
        try
        {
            if (GdipCreateBitmapFromStream(stream, out bitmap) != 0 || bitmap == 0) return null;
            if (GdipGetImageWidth(bitmap, out int width) != 0 || GdipGetImageHeight(bitmap, out int height) != 0 || width is <= 0 or > LongestSide || height is <= 0 or > LongestSide) return null;
            var area = new Area { Width = width, Height = height };
            if (GdipBitmapLockBits(bitmap, ref area, ReadOnly, Argb, out var bits) != 0) return null;
            var points = new byte[width * height * 4];
            // Line by line: a line can be longer than its points, and the lines can stand upside down.
            for (int y = 0; y < height; y++) Marshal.Copy(bits.First + y * bits.Stride, points, y * width * 4, width * 4);
            GdipBitmapUnlockBits(bitmap, ref bits);
            // Windows has blue first.
            for (int i = 0; i < points.Length; i += 4) (points[i], points[i + 2]) = (points[i + 2], points[i]);
            return (width, height, points);
        }
        finally
        {
            if (bitmap != 0) _ = GdipDisposeImage(bitmap);
            Marshal.Release(stream);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct StartupInput { public int Version; public nint Callback; public int NoThread, NoCodecs; }
    [StructLayout(LayoutKind.Sequential)] private struct Area { public int X, Y, Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct Bits { public int Width, Height, Stride, Format; public nint First, Reserved; }

    [DllImport("shlwapi")] private static extern nint SHCreateMemStream(byte[] data, int length);
    [DllImport("gdiplus")] private static extern int GdiplusStartup(out nint token, in StartupInput input, nint output);
    [DllImport("gdiplus")] private static extern int GdipCreateBitmapFromStream(nint stream, out nint bitmap);
    [DllImport("gdiplus")] private static extern int GdipGetImageWidth(nint image, out int width);
    [DllImport("gdiplus")] private static extern int GdipGetImageHeight(nint image, out int height);
    [DllImport("gdiplus")] private static extern int GdipBitmapLockBits(nint bitmap, ref Area area, int flags, int format, out Bits bits);
    [DllImport("gdiplus")] private static extern int GdipBitmapUnlockBits(nint bitmap, ref Bits bits);
    [DllImport("gdiplus")] private static extern int GdipDisposeImage(nint image);
}
