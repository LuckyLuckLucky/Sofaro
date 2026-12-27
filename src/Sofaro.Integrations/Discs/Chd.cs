using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Sofaro.Integrations.Discs;

/// <summary>Reads pieces of a .chd, version 5, without unpacking the rest: a list says where each block lies and how it is packed. Only for data: a block of music (FLAC),
/// the newer Zstandard and files that need another one are refused with NotSupportedException.</summary>
/// <remarks>Own code for the format of MAME, nothing copied. Checked against chdman 0.289 in December 2026: 10,693 sectors of a real disc were the same.</remarks>
internal sealed class Chd : IDisposable
{
    private const int Frame = 2352, WithSubcode = 2448, LongestMap = 64 << 20;
    private const int Plain = 4, Self = 5, Parent = 6, ShortRun = 7, LongRun = 8, SelfAgain = 9, SelfNext = 10, Empty = 20;
    private const long MostBlocks = 4_200_000; // Those of the largest DVD, in the smallest blocks chdman makes.
    private readonly record struct Block(byte Kind, int Length, long At);

    private readonly FileStream file;
    private readonly string[] codecs;
    private readonly Block[] map;
    private readonly int size;
    private readonly byte[] block;
    private long held = -1;

    public int Unit { get; }
    public long Units { get; }
    /// <summary>What it says about its tracks: the mark of each note and its text.</summary>
    public (string Mark, string Text)[] Notes { get; }

    public Chd(string path)
    {
        file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
        try
        {
            var head = At(0, 124);
            if (!head.AsSpan().StartsWith("MComprHD"u8)) throw new InvalidDataException("No .chd");
            if (Int(head, 12) != 5) throw new NotSupportedException("An old .chd");
            codecs = [.. Enumerable.Range(0, 4).Select(i => Encoding.ASCII.GetString(head, 16 + i * 4, 4))];
            long length = Long(head, 32), mapAt = Long(head, 40), note = Long(head, 48);
            (size, Unit) = (Int(head, 56), Int(head, 60));
            if (head.AsSpan(104, 20).ContainsAnyExcept((byte)0)) throw new NotSupportedException("It needs another .chd");
            if (size is < 512 or > 1 << 20 || Unit is < 512 || size % Unit != 0 || length <= 0 || length / size > MostBlocks) throw new InvalidDataException("The head of the .chd is damaged");
            Units = length / Unit;
            map = Map(mapAt, (int)((length + size - 1) / size), codecs[0] == "\0\0\0\0");
            Notes = [.. Read(note)];
            block = new byte[size];
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Dispose() => file.Dispose();

    private static int Int(byte[] from, int at) => BinaryPrimitives.ReadInt32BigEndian(from.AsSpan(at));
    private static long Long(byte[] from, int at) => BinaryPrimitives.ReadInt64BigEndian(from.AsSpan(at));
    private static long Six(byte[] from, int at) => (long)BinaryPrimitives.ReadUInt16BigEndian(from.AsSpan(at)) << 32 | BinaryPrimitives.ReadUInt32BigEndian(from.AsSpan(at + 2));

    private byte[] At(long place, int length)
    {
        if (place < 0 || length < 0 || place + length > file.Length) throw new InvalidDataException("The .chd is cut off");
        var bytes = new byte[length];
        file.Position = place;
        file.ReadExactly(bytes);
        return bytes;
    }

    private IEnumerable<(string, string)> Read(long at)
    {
        for (int i = 0; at != 0 && i < 200; i++)
        {
            var head = At(at, 16);
            int length = Int(head, 4) & 0xFFFFFF;
            if (length < 4096) yield return (Encoding.ASCII.GetString(head, 0, 4), Encoding.ASCII.GetString(At(at + 16, length)).TrimEnd('\0'));
            at = Long(head, 8);
        }
    }

    private Block[] Map(long at, int count, bool plain)
    {
        var all = new Block[count];
        if (plain)
        {
            var places = At(at, checked(count * 4));
            // At the beginning lies the head, so a block there is one of zeros that was left out.
            for (int i = 0; i < count; i++) all[i] = Int(places, i * 4) is 0 ? new(Empty, 0, 0) : new(Plain, size, (long)(uint)Int(places, i * 4) * size);
            return all;
        }
        var head = At(at, 16);
        int length = Int(head, 0);
        if (length is < 0 or > LongestMap) throw new InvalidDataException("The list of the .chd is damaged");
        var bits = new Bits(At(at + 16, length));
        var kinds = new byte[count];
        var tree = Tree(ref bits);
        int One(ref Bits from) { var (value, long_) = tree[from.Peek(8)]; if (long_ == 0) throw new InvalidDataException("The list of the .chd is damaged"); from.Skip(long_); return value; }
        byte last = 0;
        for (int i = 0, more = 0; i < count; i++)
        {
            if (more > 0) more--;
            else
                switch (One(ref bits))
                {
                    case ShortRun: more = 2 + One(ref bits); break;
                    case LongRun: more = 18 + (One(ref bits) << 4); more += One(ref bits); break;
                    case var kind: last = (byte)kind; break;
                }
            kinds[i] = last;
        }
        long place = Six(head, 4), same = 0;
        for (int i = 0; i < count; i++)
            switch (kinds[i])
            {
                case < Plain:
                    int packed = bits.Take(head[12]);
                    if (packed > size) throw new InvalidDataException("A block of the .chd is longer than unpacked");
                    bits.Take(16);
                    all[i] = new(kinds[i], packed, place);
                    place += packed;
                    break;
                case Plain:
                    bits.Take(16);
                    all[i] = new(Plain, size, place);
                    place += size;
                    break;
                case Self: all[i] = new(Self, 0, same = bits.Take(head[13])); break;
                case SelfAgain: all[i] = new(Self, 0, same); break;
                case SelfNext: all[i] = new(Self, 0, ++same); break;
                default: all[i] = new(Parent, 0, 0); break;
            }
        return all;
    }

    // The shorter a kind is written, the more often it comes. Sixteen kinds, at most eight bits. For every eight bits that can come: which one it is, and how many of them belong to it.
    private static (byte Value, byte Length)[] Tree(ref Bits bits)
    {
        var lengths = new int[16];
        for (int i = 0; i < 16;)
        {
            int length = bits.Take(4);
            if (length != 1 || (length = bits.Take(4)) == 1) lengths[i++] = length;
            else for (int more = bits.Take(4) + 3; more > 0 && i < 16; more--) lengths[i++] = length;
        }
        var start = new int[17];
        for (int length = 16, at = 0; length > 0; length--)
        {
            int next = at + lengths.Count(one => one == length) >> 1;
            (start[length], at) = (at, next);
        }
        var all = new (byte, byte)[256];
        for (int i = 0; i < 16; i++)
        {
            if (lengths[i] is not (> 0 and <= 8 and var length)) continue;
            int from = start[length]++ << 8 - length;
            if (from + (1 << 8 - length) > 256) throw new InvalidDataException("The list of the .chd is damaged");
            all.AsSpan(from, 1 << 8 - length).Fill(((byte)i, (byte)length));
        }
        return all;
    }

    private struct Bits(byte[] from)
    {
        private long at;
        public readonly int Peek(int count)
        {
            int value = 0;
            for (long i = at; i < at + count; i++) value = value << 1 | (i >> 3 < from.Length ? from[i >> 3] >> (int)(7 - (i & 7)) & 1 : 0);
            return value;
        }
        public void Skip(int count) => at += count;
        public int Take(int count) { int value = Peek(count); at += count; return at <= (long)from.Length * 8 + 64 ? value : throw new InvalidDataException("The list of the .chd is damaged"); }
    }

    /// <summary>One sector, with the bytes around its data where the disc has them. Good until the next one is read.</summary>
    public ReadOnlySpan<byte> Sector(long unit)
    {
        if (unit < 0 || unit >= Units) return default;
        long number = unit / (size / Unit);
        if (number != held)
        {
            held = -1;
            Unpack(number);
            held = number;
        }
        return block.AsSpan((int)(unit % (size / Unit)) * Unit, Unit);
    }

    private void Unpack(long number)
    {
        var one = map[number];
        for (int i = 0; one.Kind == Self; i++) one = one.At >= 0 && one.At < map.Length && i < 100 ? map[one.At] : throw new InvalidDataException("The list of the .chd is damaged");
        if (one.Kind == Empty)
        {
            Array.Clear(block);
            return;
        }
        if (one.Kind == Parent) throw new NotSupportedException("It needs another .chd");
        var packed = At(one.At, one.Length);
        if (one.Kind == Plain) { packed.CopyTo(block, 0); return; }
        var codec = codecs[one.Kind];
        if (codec is "lzma") Lzma.Unpack(packed, block);
        else if (codec is "zlib") Inflate(packed, block);
        else if (codec is "cdlz" or "cdzl" && Unit == WithSubcode)
        {
            // First one bit for each sector whose mark and checksums were left out, then the length of the data.
            int frames = size / Unit, marks = (frames + 7) / 8, wide = size < 65536 ? 2 : 3;
            if (packed.Length < marks + wide) throw new InvalidDataException("A block of the .chd is damaged");
            int length = 0;
            for (int i = 0; i < wide; i++) length = length << 8 | packed[marks + i];
            if (length > packed.Length - marks - wide) throw new InvalidDataException("A block of the .chd is damaged");
            var data = packed.AsMemory(marks + wide, length);
            var frame = new byte[frames * Frame];
            if (codec == "cdlz") Lzma.Unpack(data.Span, frame);
            else Inflate(data, frame);
            Array.Clear(block);
            for (int i = 0; i < frames; i++)
            {
                var to = block.AsSpan(i * Unit, Frame);
                frame.AsSpan(i * Frame, Frame).CopyTo(to);
                if ((packed[i / 8] >> i % 8 & 1) != 0) DiscImage.Mark.CopyTo(to);
            }
        }
        else throw new NotSupportedException($"Packed with {codec}");
    }

    private static void Inflate(ReadOnlyMemory<byte> packed, byte[] to)
    {
        using var stream = new DeflateStream(new MemoryStream(packed.ToArray()), CompressionMode.Decompress);
        try { stream.ReadExactly(to); }
        catch (EndOfStreamException) { throw new InvalidDataException("A block of the .chd is damaged"); }
    }
}
