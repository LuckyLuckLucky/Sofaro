using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

/// <summary>A small message at the lower right of the screen, over a game. A window of its own that is never active, takes no click and is in no list of
/// Windows, so the game does not notice it. Nothing is put into the game. Drawn with what Windows brings along (GDI+), on a thread of its own that is
/// only there while messages wait.</summary>
[SupportedOSPlatform("windows")]
public sealed class MessageWindow : IDisposable
{
    private const int StaysMs = 4_500, FadeMs = 220, StepMs = 15, Most = 8;
    private readonly ConcurrentQueue<PlayMessage> waiting = new();
    private readonly Lock sync = new();
    private Thread? thread;
    private volatile bool closed;

    // False: nothing can lie over the picture right now. Exclusive fullscreen belongs to one program alone, and a window over it could throw it out.
    public static bool Fits => SHQueryUserNotificationState(out int state) != 0 || state is not (3 or 1); // 3: Direct3D over the whole screen, 1: nobody is there.

    public void Show(PlayMessage message)
    {
        if (closed || waiting.Count >= Most) return;
        waiting.Enqueue(message);
        lock (sync)
        {
            if (thread != null) return;
            thread = new(Run) { IsBackground = true, Name = "Messages" };
            thread.Start();
        }
    }

    private void Run()
    {
        while (true)
        {
            while (!closed && waiting.TryDequeue(out var next))
                if (Fits) Pop(next);
            lock (sync)
            {
                if (!closed && !waiting.IsEmpty) continue;
                thread = null;
                return;
            }
        }
    }

    private void Pop(PlayMessage message)
    {
        // The screen of the game, and its size of letters.
        nint monitor = MonitorFromWindow(GetForegroundWindow(), 2);
        var info = new Info { Size = Marshal.SizeOf<Info>() };
        if (!GetMonitorInfoW(monitor, ref info)) return;
        float scale = (info.All.Bottom - info.All.Top) / 1080f;
        using var picture = Card.Draw(message, scale);
        if (picture == null) return;

        // Layered, clicks go through, no button in the task bar, never active, always on top.
        nint window = CreateWindowExW(0x80000 | 0x20 | 0x80 | 0x8000000 | 0x8, "Static", "", 0x80000000, 0, 0, 0, 0, 0, 0, 0, 0);
        if (window == 0) return;
        try
        {
            int margin = (int)(28 * scale);
            var at = new Point { X = info.All.Right - picture.Width - margin, Y = info.All.Bottom - picture.Height - margin };
            if (!Paint(window, picture, at, 0)) return;
            ShowWindow(window, 8); // Without making it active.
            Fade(0, 1);
            for (long until = Environment.TickCount64 + StaysMs; Environment.TickCount64 < until && !closed;)
            {
                Pump();
                Thread.Sleep(50);
            }
            Fade(1, 0);

            void Fade(float from, float to)
            {
                long begun = Environment.TickCount64;
                for (float part = 0; part < 1 && !closed;)
                {
                    part = Math.Min(1, (Environment.TickCount64 - begun) / (float)FadeMs);
                    float seen = from + (to - from) * part;
                    Paint(window, picture, at with { Y = at.Y + (int)((1 - seen) * 18 * scale) }, (byte)(seen * 255));
                    Pump();
                    Thread.Sleep(StepMs);
                }
            }
        }
        finally { DestroyWindow(window); }

        void Pump() { while (PeekMessageW(out var one, 0, 0, 0, 1)) DispatchMessageW(one); }
    }

    private static bool Paint(nint window, Card picture, Point at, byte seen)
    {
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen), before = SelectObject(memory, picture.Bitmap);
        try
        {
            var size = new Point { X = picture.Width, Y = picture.Height };
            var from = new Point();
            var blend = new Blend { Alpha = seen, Format = 1 };
            return UpdateLayeredWindow(window, screen, at, size, memory, from, 0, blend, 2);
        }
        finally
        {
            SelectObject(memory, before);
            DeleteDC(memory);
            _ = ReleaseDC(0, screen);
        }
    }

    public void Dispose()
    {
        closed = true;
        Thread? last;
        lock (sync) last = thread;
        last?.Join(1000);
    }

    // The picture of one message, with soft corners.
    internal sealed class Card : IDisposable
    {
        internal nint Bitmap { get; private set; }
        internal int Width { get; private init; }
        internal int Height { get; private init; }

        internal static Card? Draw(PlayMessage message, float scale)
        {
            if (!WindowsPicture.Ready) return null;
            float P(float points) => points * scale;
            int width = (int)P(520), height = (int)P(116);
            nint image = 0, drawing = 0, path = 0, icon = 0, family = 0;
            List<nint> brushes = [], fonts = [];
            nint format = 0;
            try
            {
                if (GdipCreateBitmapFromScan0(width, height, 0, 0xE200B, 0, out image) != 0 || GdipGetImageGraphicsContext(image, out drawing) != 0) return null;
                _ = GdipSetSmoothingMode(drawing, 4);
                _ = GdipSetTextRenderingHint(drawing, 3); // No coloured edges: they would shine on a clear ground.
                _ = GdipSetInterpolationMode(drawing, 7);
                float round = P(18) * 2;
                _ = GdipCreatePath(0, out path);
                _ = GdipAddPathArc(path, 0, 0, round, round, 180, 90);
                _ = GdipAddPathArc(path, width - round - 1, 0, round, round, 270, 90);
                _ = GdipAddPathArc(path, width - round - 1, height - round - 1, round, round, 0, 90);
                _ = GdipAddPathArc(path, 0, height - round - 1, round, round, 90, 90);
                _ = GdipClosePathFigure(path);
                _ = GdipFillPath(drawing, Brush(0xF2101014), path);

                float left = P(24);
                if (message.Icon != null && File.Exists(message.Icon) && GdipLoadImageFromFile(message.Icon, out icon) == 0)
                {
                    float side = P(68);
                    if (GdipDrawImageRect(drawing, icon, P(24), (height - side) / 2, side, side) == 0) left = P(24) + side + P(20);
                }
                if (GdipCreateFontFamilyFromName("Segoe UI", 0, out family) != 0) return null;
                _ = GdipCreateStringFormat(0x1000, 0, out format); // One line.
                _ = GdipSetStringFormatTrimming(format, 3); // Three points at its end.
                bool more = message.Text != "";
                float top = more ? P(17) : P(28);
                Line(message.Head, 15, 1, 0xFFB9BCC6, top, 22);
                Line(message.Title, 23, 1, 0xFFFFFFFF, top + P(21), 34);
                if (more) Line(message.Text, 16, 0, 0xFFB9BCC6, top + P(55), 26);
                return GdipCreateHBITMAPFromBitmap(image, out nint bitmap, 0) == 0 ? new() { Bitmap = bitmap, Width = width, Height = height } : null;

                void Line(string text, float size, int style, uint colour, float at, float high)
                {
                    if (GdipCreateFont(family, P(size), style, 2, out nint font) != 0) return;
                    fonts.Add(font);
                    var area = new AreaF { X = left, Y = at, Width = width - left - P(20), Height = P(high) };
                    _ = GdipDrawString(drawing, text.ReplaceLineEndings(" "), -1, font, area, format, Brush(colour));
                }

                nint Brush(uint colour)
                {
                    _ = GdipCreateSolidFill(colour, out nint brush);
                    brushes.Add(brush);
                    return brush;
                }
            }
            finally
            {
                foreach (var font in fonts) _ = GdipDeleteFont(font);
                foreach (var brush in brushes) _ = GdipDeleteBrush(brush);
                if (format != 0) _ = GdipDeleteStringFormat(format);
                if (family != 0) _ = GdipDeleteFontFamily(family);
                if (icon != 0) _ = GdipDisposeImage(icon);
                if (path != 0) _ = GdipDeletePath(path);
                if (drawing != 0) _ = GdipDeleteGraphics(drawing);
                if (image != 0) _ = GdipDisposeImage(image);
            }
        }

        public void Dispose()
        {
            if (Bitmap != 0) DeleteObject(Bitmap);
            Bitmap = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private record struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Info { public int Size; public Bounds All, Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct Blend { public byte Operation, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)] private struct AreaF { public float X, Y, Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint Kind; public nint A, B; public uint Time; public Point At; public uint More; }

    [DllImport("shell32")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, int nearest);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref Info info);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint more, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint program, nint data);
    [DllImport("user32")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int how);
    [DllImport("user32")] private static extern bool UpdateLayeredWindow(nint window, nint screen, in Point at, in Point size, nint memory, in Point from, uint key, in Blend blend, uint flags);
    [DllImport("user32")] private static extern bool PeekMessageW(out Message message, nint window, uint first, uint last, uint remove);
    [DllImport("user32")] private static extern nint DispatchMessageW(in Message message);
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("user32")] private static extern int ReleaseDC(nint window, nint context);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint context);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint context);
    [DllImport("gdi32")] private static extern nint SelectObject(nint context, nint what);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint what);
    [DllImport("gdiplus")] private static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint points, out nint image);
    [DllImport("gdiplus")] private static extern int GdipGetImageGraphicsContext(nint image, out nint drawing);
    [DllImport("gdiplus")] private static extern int GdipDeleteGraphics(nint drawing);
    [DllImport("gdiplus")] private static extern int GdipSetSmoothingMode(nint drawing, int mode);
    [DllImport("gdiplus")] private static extern int GdipSetTextRenderingHint(nint drawing, int mode);
    [DllImport("gdiplus")] private static extern int GdipSetInterpolationMode(nint drawing, int mode);
    [DllImport("gdiplus")] private static extern int GdipCreatePath(int fill, out nint path);
    [DllImport("gdiplus")] private static extern int GdipAddPathArc(nint path, float x, float y, float width, float height, float from, float turn);
    [DllImport("gdiplus")] private static extern int GdipClosePathFigure(nint path);
    [DllImport("gdiplus")] private static extern int GdipDeletePath(nint path);
    [DllImport("gdiplus")] private static extern int GdipFillPath(nint drawing, nint brush, nint path);
    [DllImport("gdiplus")] private static extern int GdipCreateSolidFill(uint colour, out nint brush);
    [DllImport("gdiplus")] private static extern int GdipDeleteBrush(nint brush);
    [DllImport("gdiplus", CharSet = CharSet.Unicode)] private static extern int GdipLoadImageFromFile(string file, out nint image);
    [DllImport("gdiplus")] private static extern int GdipDrawImageRect(nint drawing, nint image, float x, float y, float width, float height);
    [DllImport("gdiplus", CharSet = CharSet.Unicode)] private static extern int GdipCreateFontFamilyFromName(string name, nint collection, out nint family);
    [DllImport("gdiplus")] private static extern int GdipDeleteFontFamily(nint family);
    [DllImport("gdiplus")] private static extern int GdipCreateFont(nint family, float size, int style, int unit, out nint font);
    [DllImport("gdiplus")] private static extern int GdipDeleteFont(nint font);
    [DllImport("gdiplus")] private static extern int GdipCreateStringFormat(int flags, ushort language, out nint format);
    [DllImport("gdiplus")] private static extern int GdipSetStringFormatTrimming(nint format, int trimming);
    [DllImport("gdiplus")] private static extern int GdipDeleteStringFormat(nint format);
    [DllImport("gdiplus", CharSet = CharSet.Unicode)] private static extern int GdipDrawString(nint drawing, string text, int length, nint font, in AreaF area, nint format, nint brush);
    [DllImport("gdiplus")] private static extern int GdipCreateHBITMAPFromBitmap(nint image, out nint bitmap, uint ground);
    [DllImport("gdiplus")] private static extern int GdipDisposeImage(nint image);
}
