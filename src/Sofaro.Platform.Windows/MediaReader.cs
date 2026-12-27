using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Sofaro.Core;

namespace Sofaro.Platform.Windows;

// The few calls of Media Foundation (part of Windows) that read a file as pictures and sound. Written by hand from the
// interface definitions of the Windows SDK, called through their tables. Everything on one worker thread.
[SupportedOSPlatform("windows")]
internal static unsafe partial class Mf
{
    internal const int Version = 0x20070, Lite = 1;
    internal const uint Broken = 0x1, NoMore = 0x2, NewType = 0x20;
    internal const uint FirstVideo = 0xFFFFFFFC, FirstAudio = 0xFFFFFFFD, All = 0xFFFFFFFE;
    [LibraryImport("mfplat")] internal static partial int MFStartup(int version, int flags);
    [LibraryImport("mfplat")] internal static partial int MFShutdown();
    [LibraryImport("mfplat")] internal static partial int MFCreateMediaType(out nint type);
    [LibraryImport("mfreadwrite", StringMarshalling = StringMarshalling.Utf16)] internal static partial int MFCreateSourceReaderFromURL(string url, nint attributes, out nint reader);

    internal static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Sub = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        Video = new("73646976-0000-0010-8000-00AA00389B71"), Audio = new("73647561-0000-0010-8000-00AA00389B71"),
        Nv12 = new("3231564E-0000-0010-8000-00AA00389B71"), Matrix = new("3e23d450-2c75-4d25-a00e-b91670d12327"), Float = new("00000003-0000-0010-8000-00AA00389B71"),
        FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), Stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"),
        Rate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"),
        Aperture = new("d7388766-18fe-48c6-a177-ee894867c8c4"), Shape = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), Duration = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a"), Buffer2D = new("7DC9D5F9-9ED9-44ec-9BBF-0600BB589FBB");

    internal static void Check(int result, string what)
    {
        if (result < 0) throw new IOException($"{what}: 0x{result:X8}", result);
    }

    private static nint At(nint that, int slot) => ((nint*)*(nint*)that)[slot];
    internal static void Release(ref nint that)
    {
        if (that != 0) ((delegate* unmanaged<nint, uint>)At(that, 2))(that);
        that = 0;
    }
    internal static bool Query(nint that, Guid id, out nint other)
    {
        nint found = 0;
        int result = ((delegate* unmanaged<nint, Guid*, nint*, int>)At(that, 0))(that, &id, &found);
        other = found;
        return result >= 0;
    }

    // IMFAttributes begins at 3.
    internal static bool GetUInt32(nint that, Guid key, out uint value)
    {
        uint v = 0;
        int result = ((delegate* unmanaged<nint, Guid*, uint*, int>)At(that, 7))(that, &key, &v);
        value = v;
        return result >= 0;
    }
    internal static bool GetUInt64(nint that, Guid key, out ulong value)
    {
        ulong v = 0;
        int result = ((delegate* unmanaged<nint, Guid*, ulong*, int>)At(that, 8))(that, &key, &v);
        value = v;
        return result >= 0;
    }
    // How much of the stored picture is meant to be seen: x, y, width, height.
    internal static (int X, int Y, int Width, int Height)? Area(nint that)
    {
        Guid key = Aperture;
        byte* data = stackalloc byte[16];
        uint size = 0;
        if (((delegate* unmanaged<nint, Guid*, byte*, uint, uint*, int>)At(that, 15))(that, &key, data, 16, &size) < 0 || size != 16) return null;
        return (*(short*)(data + 2), *(short*)(data + 6), *(int*)(data + 8), *(int*)(data + 12));
    }
    internal static void SetGuid(nint that, Guid key, Guid value) => Check(((delegate* unmanaged<nint, Guid*, Guid*, int>)At(that, 24))(that, &key, &value), "SetGUID");

    // IMFSourceReader
    internal static void Select(nint reader, uint stream, bool on) => Check(((delegate* unmanaged<nint, uint, int, int>)At(reader, 4))(reader, stream, on ? 1 : 0), "SetStreamSelection");
    internal static int CurrentType(nint reader, uint stream, out nint type)
    {
        nint t = 0;
        int result = ((delegate* unmanaged<nint, uint, nint*, int>)At(reader, 6))(reader, stream, &t);
        type = t;
        return result;
    }
    internal static int SetType(nint reader, uint stream, nint type) => ((delegate* unmanaged<nint, uint, uint*, nint, int>)At(reader, 7))(reader, stream, null, type);
    internal static int ReadSample(nint reader, uint stream, out uint flags, out long time, out nint sample)
    {
        uint actual = 0, f = 0;
        long t = 0;
        nint s = 0;
        int result = ((delegate* unmanaged<nint, uint, uint, uint*, uint*, long*, nint*, int>)At(reader, 9))(reader, stream, 0, &actual, &f, &t, &s);
        (flags, time, sample) = (f, t, s);
        return result;
    }

    // A PROPVARIANT: its kind first, the value after eight bytes.
    internal static double Length(nint reader)
    {
        Guid key = Duration;
        long* value = stackalloc long[3];
        new Span<long>(value, 3).Clear();
        int result = ((delegate* unmanaged<nint, uint, Guid*, long*, int>)At(reader, 12))(reader, 0xFFFFFFFF, &key, value);
        return result >= 0 && *(ushort*)value == 21 ? value[1] / 1e7 : 0;
    }
    internal static void Jump(nint reader, double seconds)
    {
        Guid none = default;
        long* value = stackalloc long[3];
        (value[0], value[1], value[2]) = (20, (long)(seconds * 1e7), 0);
        Check(((delegate* unmanaged<nint, Guid*, long*, int>)At(reader, 8))(reader, &none, value), "Jump");
    }

    // IMFSample begins at 33, ConvertToContiguousBuffer and GetBufferByIndex. IMFMediaBuffer: Lock, Unlock. IMF2DBuffer: Lock2D, Unlock2D.
    internal static nint BufferOf(nint sample)
    {
        nint buffer = 0;
        Check(((delegate* unmanaged<nint, nint*, int>)At(sample, 41))(sample, &buffer), "ConvertToContiguousBuffer");
        return buffer;
    }
    internal static byte* Lock(nint buffer, out int length)
    {
        byte* data = null;
        uint most = 0, now = 0;
        Check(((delegate* unmanaged<nint, byte**, uint*, uint*, int>)At(buffer, 3))(buffer, &data, &most, &now), "Lock");
        length = (int)now;
        return data;
    }
    internal static void Unlock(nint buffer) => ((delegate* unmanaged<nint, int>)At(buffer, 4))(buffer);
    internal static byte* Lock2D(nint buffer, out int pitch)
    {
        byte* data = null;
        int p = 0;
        Check(((delegate* unmanaged<nint, byte**, int*, int>)At(buffer, 3))(buffer, &data, &p), "Lock2D");
        pitch = p;
        return data;
    }
}

/// <summary>Reads one stream of a video with what Windows brings along: H.264 and AAC in MP4, for example the trailers of
/// Playnite and Steam. The pictures stay as the file holds them, the graphics card turns them into colours.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaReader : ITrailerReader
{
    private nint reader;
    private readonly bool video;
    private bool started, ended, hd;
    private int width, height, stride, left, top, stored;
    private double shape = 1;

    public int Rate { get; private set; }
    public int Channels { get; private set; }
    public double Length { get; private set; }

    // Null when the file has no such stream. Everything on the thread that opened it. From is a time in seconds: the pictures
    // begin with the last whole one before it.
    public static MediaReader? Picture(string file, double from = 0) => Open(file, true, from);
    public static MediaReader? Sound(string file, double from = 0) => Open(file, false, from);

    private static MediaReader? Open(string file, bool video, double from)
    {
        var made = new MediaReader(video);
        bool there = false;
        try { return (there = made.Start(file, from)) ? made : null; }
        finally { if (!there) made.Dispose(); }
    }

    private MediaReader(bool video) => this.video = video;
    private uint Stream => video ? Mf.FirstVideo : Mf.FirstAudio;

    private bool Start(string file, double from)
    {
        Mf.Check(Mf.MFStartup(Mf.Version, Mf.Lite), "Start");
        started = true;
        Mf.Check(Mf.MFCreateSourceReaderFromURL(file, 0, out reader), "Open");
        Mf.Select(reader, Mf.All, false);
        if (Mf.CurrentType(reader, Stream, out var there) < 0) return false;
        Mf.Release(ref there);
        Mf.Select(reader, Stream, true);
        Mf.Check(Mf.MFCreateMediaType(out var wanted), "Type");
        try
        {
            Mf.SetGuid(wanted, Mf.Major, video ? Mf.Video : Mf.Audio);
            Mf.SetGuid(wanted, Mf.Sub, video ? Mf.Nv12 : Mf.Float);
            Mf.Check(Mf.SetType(reader, Stream, wanted), "Decoder");
        }
        finally { Mf.Release(ref wanted); }
        Describe();
        Length = Mf.Length(reader);
        if (from > 0) Mf.Jump(reader, from);
        return true;
    }

    private void Describe()
    {
        Mf.Check(Mf.CurrentType(reader, Stream, out var type), "Type");
        try
        {
            if (!video)
            {
                Rate = Mf.GetUInt32(type, Mf.Rate, out var r) ? (int)r : 0;
                Channels = Mf.GetUInt32(type, Mf.Channels, out var c) ? (int)c : 0;
                if (Rate is < 8000 or > 192000 || Channels is < 1 or > 8) throw new InvalidDataException("Unusual sound");
                return;
            }
            if (!Mf.GetUInt64(type, Mf.FrameSize, out var size)) throw new InvalidDataException("No size");
            (width, height) = ((int)(size >> 32), (int)(uint)size);
            if (width is < 2 or > 8192 || height is < 2 or > 8192) throw new InvalidDataException("Unusual size");
            stored = height;
            stride = Mf.GetUInt32(type, Mf.Stride, out var s) ? Math.Abs((int)s) : width;
            (left, top) = (0, 0);
            // It can be stored larger than it is meant to be seen.
            if (Mf.Area(type) is var (x, y, w, h) && x >= 0 && y >= 0 && w > 0 && h > 0 && x + w <= width && y + h <= height) (left, top, width, height) = (x, y, w, h);
            shape = Mf.GetUInt64(type, Mf.Shape, out var points) && (uint)points != 0 && (points >> 32) / (double)(uint)points is > .2 and < 5 and var ratio ? ratio : 1;
            hd = Mf.GetUInt32(type, Mf.Matrix, out var matrix) && matrix is 1 or 2 ? matrix == 1 : height >= 720;
        }
        finally { Mf.Release(ref type); }
    }

    private bool Next(out nint sample, out double at)
    {
        (sample, at) = (0, 0);
        while (!ended)
        {
            Mf.Check(Mf.ReadSample(reader, Stream, out var flags, out var time, out sample), "Read");
            ended = (flags & Mf.NoMore) != 0;
            if ((flags & Mf.Broken) != 0)
            {
                Mf.Release(ref sample);
                throw new InvalidDataException("The video is damaged");
            }
            if ((flags & Mf.NewType) != 0) Describe();
            at = time / 1e7;
            if (sample != 0) return true;
        }
        return false;
    }

    public bool NextPicture(TrailerPicture into)
    {
        if (!Next(out var sample, out into.At)) return false;
        nint buffer = 0;
        try
        {
            buffer = Mf.BufferOf(sample);
            (into.Width, into.Height, into.Hd, into.Shape) = (width, height, hd, shape);
            int colour = TrailerPicture.Half(width) * 2, length = width * height + colour * TrailerPicture.Half(height);
            if (into.Data.Length != length) into.Data = new byte[length];
            if (Mf.Query(buffer, Mf.Buffer2D, out var flat))
            {
                var from = Mf.Lock2D(flat, out int pitch);
                try { Copy(from, pitch, into.Data, colour); }
                finally
                {
                    Mf.Unlock(flat);
                    Mf.Release(ref flat);
                }
            }
            else
            {
                var from = Mf.Lock(buffer, out int there);
                try
                {
                    if ((long)stride * stored * 3 / 2 > there) throw new InvalidDataException("The picture is too short");
                    Copy(from, stride, into.Data, colour);
                }
                finally { Mf.Unlock(buffer); }
            }
            return true;
        }
        finally
        {
            Mf.Release(ref buffer);
            Mf.Release(ref sample);
        }
    }

    private void Copy(byte* from, int pitch, byte[] data, int colour)
    {
        fixed (byte* to = data)
        {
            for (int y = 0; y < height; y++) Buffer.MemoryCopy(from + (long)(top + y) * pitch + left, to + (long)y * width, width, width);
            // The colours begin after the stored height, not after the seen one.
            byte* second = from + (long)(stored + top / 2) * pitch + left / 2 * 2, end = to + (long)width * height;
            for (int y = 0; y < TrailerPicture.Half(height); y++) Buffer.MemoryCopy(second + (long)y * pitch, end + (long)y * colour, colour, colour);
        }
    }

    public bool NextSound(ref float[] data, out int length, out double at)
    {
        length = 0;
        if (!Next(out var sample, out at)) return false;
        nint buffer = 0;
        try
        {
            buffer = Mf.BufferOf(sample);
            var from = Mf.Lock(buffer, out int bytes);
            try
            {
                length = bytes / sizeof(float);
                if (data.Length < length) data = new float[length];
                new ReadOnlySpan<float>(from, length).CopyTo(data);
            }
            finally { Mf.Unlock(buffer); }
            return true;
        }
        finally
        {
            Mf.Release(ref buffer);
            Mf.Release(ref sample);
        }
    }

    public void Dispose()
    {
        Mf.Release(ref reader);
        if (started) Mf.MFShutdown();
        started = false;
    }
}
