using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Sofaro.Platform.Windows;

/// <summary>The pages of a .pdf as pictures, made by the part of Windows that is there for it (Windows.Data.Pdf). Only on a worker, one call at a time. Everything
/// that goes wrong is an InvalidDataException with a sentence for the log.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class PdfFile : IDisposable
{
    private static readonly Guid Statics = new("433a0b5f-c007-4788-90f2-08143d922599"), Options = new("3c98056f-b7cf-4c29-9a04-52d90267f425"), Async = new("00000036-0000-0000-c000-000000000046"),
        RandomStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private const int Slow = 30_000;

    private nint document, file;

    public int Pages { get; }

    // Places in the tables of functions, counted with the six that every object of this kind has.
    public PdfFile(string path)
    {
        nint statics = 0, work = 0;
        try
        {
            Check(CreateRandomAccessStreamOnFile(Path.GetFullPath(path), 0, RandomStream, out file), "it could not be opened");
            using (var name = new Name("Windows.Data.Pdf.PdfDocument")) Check(RoGetActivationFactory(name.Handle, Statics, out statics), "Windows has no reader for it");
            Check(((delegate* unmanaged<nint, nint, nint*, int>)Function(statics, 8))(statics, file, &work), "it is no .pdf file");
            Wait(work, default);
            nint made;
            Check(((delegate* unmanaged<nint, nint*, int>)Function(work, 8))(work, &made), "it is damaged or has a password");
            document = made;
            uint count;
            Check(((delegate* unmanaged<nint, uint*, int>)Function(document, 7))(document, &count), "it is damaged");
            Pages = count is > 0 and < 100_000 ? (int)count : throw new InvalidDataException("it has no pages");
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Free(ref work);
            Free(ref statics);
        }
    }

    // A .png of one page, at most that wide and high, in points. The page keeps its shape.
    public byte[] Page(int number, int wide, int high, CancellationToken stop = default)
    {
        ObjectDisposedException.ThrowIf(document == 0, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)number, (uint)Pages, nameof(number));
        nint page = 0, options = 0, plain = 0, memory = 0, stream = 0, work = 0;
        try
        {
            Check(((delegate* unmanaged<nint, uint, nint*, int>)Function(document, 6))(document, (uint)number, &page), "a page is damaged");
            Area size;
            Check(((delegate* unmanaged<nint, Area*, int>)Function(page, 10))(page, &size), "a page is damaged");
            if (!(size.Width > 0 && size.Height > 0)) throw new InvalidDataException("a page has no size");
            double scale = Math.Min(wide / (double)size.Width, high / (double)size.Height);
            using (var name = new Name("Windows.Data.Pdf.PdfPageRenderOptions")) Check(RoActivateInstance(name.Handle, out plain), "Windows has no reader for it");
            Check(Marshal.QueryInterface(plain, Options, out options), "Windows has no reader for it");
            Check(((delegate* unmanaged<nint, uint, int>)Function(options, 9))(options, (uint)Math.Clamp(Math.Round(size.Width * scale), 1, wide)), "a page has no size");
            Check(((delegate* unmanaged<nint, uint, int>)Function(options, 11))(options, (uint)Math.Clamp(Math.Round(size.Height * scale), 1, high)), "a page has no size");
            Check(CreateStreamOnHGlobal(0, true, out memory), "there is no memory for a page");
            Check(CreateRandomAccessStreamOverStream(memory, 0, RandomStream, out stream), "there is no memory for a page");
            Check(((delegate* unmanaged<nint, nint, nint, nint*, int>)Function(page, 7))(page, stream, options, &work), "a page could not be drawn");
            Wait(work, stop);
            Check(((delegate* unmanaged<nint, int>)Function(work, 8))(work), "a page could not be drawn");
            Check(GetHGlobalFromStream(memory, out nint block), "a page could not be drawn");
            long length = (long)GlobalSize(block);
            var from = GlobalLock(block);
            if (from == 0) throw new InvalidDataException("a page could not be drawn");
            try { return new ReadOnlySpan<byte>((void*)from, checked((int)length)).ToArray(); }
            finally { GlobalUnlock(block); }
        }
        finally
        {
            Free(ref work);
            Free(ref stream);
            Free(ref memory);
            Free(ref options);
            Free(ref plain);
            Free(ref page);
        }
    }

    public void Dispose()
    {
        Free(ref document);
        Free(ref file);
        GC.SuppressFinalize(this);
    }

    ~PdfFile() => Dispose();

    // Windows works beside us. Asked now and then, because a page takes long enough.
    private static void Wait(nint work, CancellationToken stop)
    {
        Check(Marshal.QueryInterface(work, Async, out nint info), "Windows has no reader for it");
        try
        {
            for (long until = Environment.TickCount64 + Slow; ;)
            {
                int status;
                Check(((delegate* unmanaged<nint, int*, int>)Function(info, 7))(info, &status), "Windows gives no answer");
                if (status == 1) return;
                if (status != 0)
                {
                    int error = 0;
                    _ = ((delegate* unmanaged<nint, int*, int>)Function(info, 8))(info, &error);
                    throw new InvalidDataException($"it is damaged or has a password (0x{error:x8})");
                }
                if (stop.IsCancellationRequested || Environment.TickCount64 > until)
                {
                    _ = ((delegate* unmanaged<nint, int>)Function(info, 9))(info);
                    stop.ThrowIfCancellationRequested();
                    throw new InvalidDataException("it takes too long");
                }
                Thread.Sleep(2);
            }
        }
        finally { Free(ref info); }
    }

    private static void* Function(nint one, int number) => (*(void***)one)[number];

    private static void Check(int result, string problem)
    {
        if (result < 0) throw new InvalidDataException($"{problem} (0x{result:x8})");
    }

    private static void Free(ref nint one)
    {
        if (one != 0) Marshal.Release(one);
        one = 0;
    }

    private readonly struct Area { public readonly float Width, Height; }

    private sealed class Name : IDisposable
    {
        public readonly nint Handle;
        public Name(string text) => Check(WindowsCreateString(text, text.Length, out Handle), "Windows has no reader for it");
        public void Dispose() => _ = WindowsDeleteString(Handle);
    }

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int WindowsCreateString(string text, int length, out nint name);
    [LibraryImport("combase.dll")] private static partial int WindowsDeleteString(nint name);
    [LibraryImport("combase.dll")] private static partial int RoGetActivationFactory(nint name, in Guid kind, out nint factory);
    [LibraryImport("combase.dll")] private static partial int RoActivateInstance(nint name, out nint made);
    [LibraryImport("shcore.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int CreateRandomAccessStreamOnFile(string path, uint access, in Guid kind, out nint stream);
    [LibraryImport("shcore.dll")] private static partial int CreateRandomAccessStreamOverStream(nint from, uint options, in Guid kind, out nint stream);
    [LibraryImport("ole32.dll")] private static partial int CreateStreamOnHGlobal(nint memory, [MarshalAs(UnmanagedType.Bool)] bool free, out nint stream);
    [LibraryImport("ole32.dll")] private static partial int GetHGlobalFromStream(nint stream, out nint memory);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint memory);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(nint memory);
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint memory);
}
