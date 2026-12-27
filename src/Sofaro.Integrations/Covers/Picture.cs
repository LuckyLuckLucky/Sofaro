using System.Buffers.Binary;

namespace Sofaro.Integrations.Covers;

internal enum PictureState { Fine, Cut, Bad }

// Whether the shell can show a picture, without decoding it. The limits are those of CoverWorker.CheckSize.
internal static class Picture
{
    private const int Largest = 6000, MostPixels = 24000000;
    private static ReadOnlySpan<byte> PngStart => [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10];
    private static ReadOnlySpan<byte> PngEnd => [0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xae, 0x42, 0x60, 0x82];
    private static readonly uint[] Table = [.. Enumerable.Range(0, 256).Select(n =>
    {
        uint value = (uint)n;
        for (int i = 0; i < 8; i++) value = (value & 1) != 0 ? 0xedb88320 ^ (value >> 1) : value >> 1;
        return value;
    })];

    internal static bool IsPng(ReadOnlySpan<byte> data) => data.StartsWith(PngStart);

    // Cut: it starts like a picture and the end is missing, as after a broken download.
    internal static PictureState Check(ReadOnlySpan<byte> data) =>
        IsPng(data) ? Png(data) : data.StartsWith((ReadOnlySpan<byte>)[0xff, 0xd8, 0xff]) ? Jpeg(data) : PictureState.Bad;

    // Every part of a PNG carries its length and a checksum, so damage in the middle shows too.
    private static PictureState Png(ReadOnlySpan<byte> data)
    {
        bool first = true, pixels = false;
        for (data = data[8..]; ; first = false)
        {
            if (data.Length < 12) return PictureState.Cut;
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data);
            if (length > int.MaxValue) return PictureState.Bad;
            if (length > data.Length - 12) return PictureState.Cut;
            var part = data.Slice(4, 4 + (int)length);
            if (Sum(part) != BinaryPrimitives.ReadUInt32BigEndian(data[(8 + (int)length)..])) return PictureState.Bad;
            var name = part[..4];
            if (first != name.SequenceEqual("IHDR"u8)) return PictureState.Bad;
            if (first && (length != 13 || !Size(BinaryPrimitives.ReadUInt32BigEndian(part[4..]), BinaryPrimitives.ReadUInt32BigEndian(part[8..]))))
                return PictureState.Bad;
            if (name.SequenceEqual("IDAT"u8)) pixels = true;
            if (name.SequenceEqual("IEND"u8)) return pixels ? PictureState.Fine : PictureState.Bad;
            data = data[(12 + (int)length)..];
        }
    }

    private static uint Sum(ReadOnlySpan<byte> data)
    {
        uint sum = uint.MaxValue;
        foreach (byte b in data) sum = Table[(byte)(sum ^ b)] ^ (sum >> 8);
        return ~sum;
    }

    private static PictureState Jpeg(ReadOnlySpan<byte> data)
    {
        bool sized = false;
        for (data = data[2..]; ;)
        {
            if (data.Length < 4) return PictureState.Cut;
            if (data[0] != 0xff) return PictureState.Bad;
            data = data[1..];
            byte marker = data[0];
            if (marker == 0xff) continue;
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[1..]);
            if (length < 2) return PictureState.Bad;
            if (length >= data.Length) return PictureState.Cut;
            // The kinds the shell knows. Others exist and hardly any program writes them.
            if (marker is >= 0xc0 and <= 0xc3 && length >= 8)
            {
                if (!Size(BinaryPrimitives.ReadUInt16BigEndian(data[6..]), BinaryPrimitives.ReadUInt16BigEndian(data[4..]))) return PictureState.Bad;
                sized = true;
            }
            data = data[(length + 1)..];
            // From here on pixels, up to the end mark. Inside them 0xff is always followed by something else.
            if (marker == 0xda) return !sized ? PictureState.Bad : data.IndexOf((ReadOnlySpan<byte>)[0xff, 0xd9]) >= 0 ? PictureState.Fine : PictureState.Cut;
        }
    }

    private static bool Size(uint width, uint height) =>
        width is > 0 and <= Largest && height is > 0 and <= Largest && width * height <= MostPixels;

    // For thousands of covers at every start: beginning and end only. False means that it has to be read whole.
    internal static bool LooksFine(Stream file, bool png) => png ? PngLooksFine(file) : JpegLooksFine(file);

    // The same steps as Jpeg, but the long parts are jumped over and the end mark is looked for where it belongs. True only
    // when Jpeg would say so too.
    private static bool JpegLooksFine(Stream file)
    {
        const int Most = 1000; // A picture has about ten parts.
        Span<byte> part = stackalloc byte[9];
        if (file.Length < part.Length) return false;
        file.ReadExactly(part[..3]);
        if (!part[..3].SequenceEqual((ReadOnlySpan<byte>)[0xff, 0xd8, 0xff])) return false;
        bool sized = false;
        long at = 2;
        for (int i = 0; i < Most && file.Length - at >= part.Length; i++)
        {
            file.Position = at;
            file.ReadExactly(part);
            if (part[0] != 0xff) return false;
            byte marker = part[1];
            at++;
            if (marker == 0xff) continue;
            int length = BinaryPrimitives.ReadUInt16BigEndian(part[2..]);
            if (length < 2 || length >= file.Length - at) return false;
            if (marker is >= 0xc0 and <= 0xc3 && length >= 8)
            {
                if (!Size(BinaryPrimitives.ReadUInt16BigEndian(part[7..]), BinaryPrimitives.ReadUInt16BigEndian(part[5..]))) return false;
                sized = true;
            }
            at += length + 1;
            if (marker != 0xda) continue;
            var end = new byte[Math.Min(4096, file.Length - at)];
            file.Position = file.Length - end.Length;
            file.ReadExactly(end);
            return sized && end.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xff, 0xd9]) >= 0;
        }
        return false;
    }

    private static bool PngLooksFine(Stream file)
    {
        Span<byte> part = stackalloc byte[24];
        if (file.Length < 24 + PngEnd.Length) return false;
        file.ReadExactly(part);
        if (!IsPng(part) || !part[12..16].SequenceEqual("IHDR"u8) ||
            !Size(BinaryPrimitives.ReadUInt32BigEndian(part[16..]), BinaryPrimitives.ReadUInt32BigEndian(part[20..]))) return false;
        file.Seek(-PngEnd.Length, SeekOrigin.End);
        file.ReadExactly(part[..PngEnd.Length]);
        return part[..PngEnd.Length].SequenceEqual(PngEnd);
    }
}
