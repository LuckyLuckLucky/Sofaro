using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Sofaro.Platform.Windows;

// The picture of the screen with the window in front, taken in the moment before Sofaro comes to the front. Only what Windows shows: a game in exclusive fullscreen or with
// a protected picture stays black, and then there is none. It is kept outside of the memory of .NET and goes with Dispose.
[SupportedOSPlatform("windows")]
public sealed class ScreenShot : IDisposable
{
    private const int Copy = 0x00CC0020;
    private static readonly Guid Png = new("557cf406-1a04-11d3-9a73-0000f81ef32e");
    private readonly Lock sync = new();
    private nint picture;

    private ScreenShot(nint picture) => this.picture = picture;

    // Takes some 20 to 40 ms at 4K. Null: nothing is to be seen there.
    public static ScreenShot? Take()
    {
        var info = new Info { Size = Marshal.SizeOf<Info>() };
        if (!GetMonitorInfoW(MonitorFromWindow(GetForegroundWindow(), 2), ref info)) return null;
        int width = info.All.Right - info.All.Left, height = info.All.Bottom - info.All.Top;
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, width, height);
        try
        {
            if (memory == 0 || bitmap == 0) return null;
            var before = SelectObject(memory, bitmap);
            bool taken = BitBlt(memory, 0, 0, width, height, screen, info.All.Left, info.All.Top, Copy) && Seen(memory, width, height);
            SelectObject(memory, before);
            if (!taken) return null;
            var shot = new ScreenShot(bitmap);
            bitmap = 0;
            return shot;
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            _ = ReleaseDC(0, screen);
        }
    }

    // Black everywhere is no picture. A dark scene has some point that is not.
    private static bool Seen(nint memory, int width, int height)
    {
        for (int y = 1; y < 24; y++)
            for (int x = 1; x < 32; x++)
                if ((GetPixel(memory, width * x / 32, height * y / 24) & 0xFFFFFF) != 0) return true;
        return false;
    }

    // On a worker. The path of the new file. Nothing is ever written over.
    public string? Save(string folder, DateTime now)
    {
        lock (sync)
        {
            if (picture == 0 || !WindowsPicture.Ready || GdipCreateBitmapFromHBITMAP(picture, 0, out nint image) != 0) return null;
            try
            {
                Directory.CreateDirectory(folder);
                var name = now.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture);
                var path = Path.Combine(folder, name + ".png");
                for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name} ({i}).png");
                return GdipSaveImageToFile(image, path, Png, 0) == 0 ? path : null;
            }
            finally { _ = GdipDisposeImage(image); }
        }
    }

    public void Dispose()
    {
        // A picture that is being written right now is freed after it.
        lock (sync)
        {
            if (picture != 0) DeleteObject(picture);
            picture = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Info { public int Size; public Bounds All, Work; public int Flags; }
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, int nearest);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref Info info);
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("user32")] private static extern int ReleaseDC(nint window, nint context);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint context);
    [DllImport("gdi32")] private static extern nint CreateCompatibleBitmap(nint context, int width, int height);
    [DllImport("gdi32")] private static extern nint SelectObject(nint context, nint what);
    [DllImport("gdi32")] private static extern bool BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, int how);
    [DllImport("gdi32")] private static extern uint GetPixel(nint context, int x, int y);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint context);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint what);
    [DllImport("gdiplus")] private static extern int GdipCreateBitmapFromHBITMAP(nint bitmap, nint palette, out nint image);
    [DllImport("gdiplus", CharSet = CharSet.Unicode)] private static extern int GdipSaveImageToFile(nint image, string path, in Guid kind, nint options);
    [DllImport("gdiplus")] private static extern int GdipDisposeImage(nint image);
}
