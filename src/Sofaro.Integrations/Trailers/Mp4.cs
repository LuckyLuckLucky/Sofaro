using System.Buffers.Binary;

namespace Sofaro.Integrations.Trailers;

// The little that Windows does not say about a piece.
internal static class Mp4
{
    // When its first value is meant to be heard or seen, in the unit of the stream (for sound its rate). Null when it does not say so.
    internal static long? Begin(ReadOnlySpan<byte> piece)
    {
        var time = Inside(Inside(Inside(piece, "moof"u8), "traf"u8), "tfdt"u8);
        if (time.Length < 8) return null;
        return time[0] == 0 ? BinaryPrimitives.ReadUInt32BigEndian(time[4..])
            : time.Length >= 12 && BinaryPrimitives.ReadInt64BigEndian(time[4..]) is >= 0 and var begin ? begin : null;
    }

    // What the first box of this name holds. Empty when there is none.
    private static ReadOnlySpan<byte> Inside(ReadOnlySpan<byte> from, ReadOnlySpan<byte> name)
    {
        while (from.Length >= 8)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(from);
            if (size < 8 || size > from.Length) return default;
            if (from.Slice(4, 4).SequenceEqual(name)) return from[8..(int)size];
            from = from[(int)size..];
        }
        return default;
    }
}
