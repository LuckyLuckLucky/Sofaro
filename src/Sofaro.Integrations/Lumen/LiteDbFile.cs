using System.Buffers.Binary;
using System.Text;

namespace Sofaro.Integrations.Lumen;

// Reads the documents of one collection from a LiteDB 4 file, the format of Playnite 10. Only reading, only from a copy.
// The page layout was learned from LiteDB's own reader for version 7 in Playnite's source (both MIT); the code is our own.
// It is stricter than LiteDB: a broken link is an error and never a shorter result.
internal static class LiteDbFile
{
    private const int PageSize = 4096, HeaderSize = 25, Deepest = 32;
    private const uint None = uint.MaxValue;
    private const byte HeaderPage = 1, CollectionPage = 2, IndexPage = 3, DataPage = 4, ExtendPage = 5;
    private const string Signature = "** This is a LiteDB file **";

    private readonly record struct Address(uint Page, ushort Slot);
    private readonly record struct Node(Address Data, Address Next);

    // An unknown collection gives nothing: Playnite creates it with the first entry.
    public static List<Dictionary<string, object?>> Read(byte[] file, string collection)
    {
        try { return Documents(file, collection); }
        // Every number in the file can be wrong. The file is in memory, so nothing worse than these can happen.
        catch (Exception error) when (error is ArgumentException or IndexOutOfRangeException or OverflowException or DecoderFallbackException)
        {
            throw new InvalidDataException("The library file is damaged", error);
        }
    }

    private static List<Dictionary<string, object?>> Documents(byte[] file, string collection)
    {
        var header = Page(file, 0, HeaderPage);
        if (header.Text(Signature.Length) != Signature) throw new InvalidDataException("Not a library file");
        if (header.Byte() is var version and not 7) throw new InvalidDataException($"Unknown file version {version}");
        // Set while changes are being written. They are not in their place then.
        if (file[PageSize - 1] != 0) throw new InvalidDataException("The library was not closed properly");
        header.Skip(2 + 4 + 4 + 2 + 20); // change, free page, last page, user version, password
        if (header.Bytes(16).ContainsAnyExcept((byte)0)) throw new InvalidDataException("The library has a password");

        uint? start = null;
        for (int left = header.Byte(); left > 0; left--)
        {
            var name = header.Text(header.Int());
            var page = header.UInt();
            if (string.Equals(name, collection, StringComparison.OrdinalIgnoreCase)) start = page;
        }
        if (start == null) return [];

        var info = Page(file, start.Value, CollectionPage);
        info.Skip(info.Int()); // its name
        long documents = info.Long();
        info.Skip(4); // free page
        if (!info.Text(info.Int()).StartsWith("_id", StringComparison.Ordinal)) throw new InvalidDataException("No index of the ids");
        info.Skip(1);
        var at = info.Address();

        Dictionary<uint, Dictionary<ushort, Node>> nodes = [];
        Dictionary<uint, Dictionary<ushort, Address>> blocks = [];
        HashSet<Address> seen = [];
        List<Dictionary<string, object?>> found = [];
        // The first and the last node of the chain hold no document.
        while (at.Page != None)
        {
            if (!seen.Add(at)) throw new InvalidDataException("The index runs in a circle");
            if (!nodes.TryGetValue(at.Page, out var page)) nodes[at.Page] = page = Nodes(file, at.Page);
            if (!page.TryGetValue(at.Slot, out var node)) throw new InvalidDataException("A lost index entry");
            if (node.Data.Page != None)
            {
                if (!blocks.TryGetValue(node.Data.Page, out var data)) blocks[node.Data.Page] = data = Blocks(file, node.Data.Page);
                if (!data.TryGetValue(node.Data.Slot, out var place)) throw new InvalidDataException("A lost document");
                found.Add(Document(file, node.Data.Page, place));
            }
            at = node.Next;
        }
        // A link that skips some of them is valid by itself.
        if (found.Count < documents) throw new InvalidDataException("The index does not reach all documents");
        return found;
    }

    private static Dictionary<ushort, Node> Nodes(byte[] file, uint page)
    {
        var reader = Page(file, page, IndexPage);
        Dictionary<ushort, Node> nodes = [];
        for (int left = reader.Items; left > 0; left--)
        {
            var slot = reader.UShort();
            int levels = reader.Byte();
            reader.Skip(1 + 6 + 6); // the list of the same key
            reader.Skip(reader.UShort() + 1); // key and its type
            var data = reader.Address();
            reader.Skip(6);
            nodes[slot] = new(data, reader.Address());
            reader.Skip((levels - 1) * 12);
        }
        return nodes;
    }

    // Where each document of a page is: its first further page and the place of its length.
    private static Dictionary<ushort, Address> Blocks(byte[] file, uint page)
    {
        var reader = Page(file, page, DataPage);
        Dictionary<ushort, Address> blocks = [];
        for (int left = reader.Items; left > 0; left--)
        {
            var slot = reader.UShort();
            var extend = reader.UInt();
            blocks[slot] = new(extend, (ushort)reader.At);
            reader.Skip(reader.UShort());
        }
        return blocks;
    }

    private static Dictionary<string, object?> Document(byte[] file, uint page, Address place)
    {
        if (place.Page == None)
        {
            var reader = new Reader(file.AsSpan((int)page * PageSize, PageSize)) { At = place.Slot };
            var plain = new Reader(reader.Bytes(reader.UShort()));
            return Object(ref plain, 0);
        }
        using var parts = new MemoryStream();
        HashSet<uint> seen = [];
        for (uint next = place.Page; next != None;)
        {
            if (!seen.Add(next)) throw new InvalidDataException("A document runs in a circle");
            var part = Page(file, next, ExtendPage);
            next = part.Next;
            parts.Write(part.Bytes(part.Items));
        }
        var whole = new Reader(parts.GetBuffer().AsSpan(0, (int)parts.Length));
        return Object(ref whole, 0);
    }

    private static Reader Page(byte[] file, uint page, byte type)
    {
        long start = (long)page * PageSize;
        if (start + PageSize > file.Length) throw new InvalidDataException("The library file is cut off");
        var reader = new Reader(file.AsSpan((int)start, PageSize));
        if (reader.UInt() != page || reader.Byte() != type) throw new InvalidDataException("The library file is damaged");
        reader.Skip(4);
        reader.Next = reader.UInt();
        reader.Items = reader.UShort();
        reader.At = HeaderSize;
        return reader;
    }

    // BSON

    private static Dictionary<string, object?> Object(ref Reader reader, int depth)
    {
        if (depth > Deepest) throw new InvalidDataException("Nested too deeply");
        int end = reader.At + reader.Int() - 1;
        Dictionary<string, object?> values = [];
        while (reader.At < end)
        {
            var type = reader.Byte();
            var name = reader.Name();
            values[name] = Value(ref reader, type, depth);
        }
        if (reader.At != end || reader.Byte() != 0) throw new InvalidDataException("A document without an end");
        return values;
    }

    private static object? Value(ref Reader reader, byte type, int depth)
    {
        switch (type)
        {
            case 0x01: return BitConverter.Int64BitsToDouble(reader.Long());
            case 0x02:
                var text = reader.Text(reader.Int() - 1);
                reader.Skip(1);
                return text;
            case 0x03: return Object(ref reader, depth + 1);
            case 0x04: return Object(ref reader, depth + 1).Values.ToArray();
            case 0x05:
                int length = reader.Int();
                bool id = reader.Byte() == 4;
                var bytes = reader.Bytes(length);
                return id ? new Guid(bytes) : bytes.ToArray();
            case 0x07: return reader.Bytes(12).ToArray();
            case 0x08: return reader.Byte() != 0;
            case 0x09: return Time(reader.Long());
            case 0x0A or 0x7F or 0xFF: return null;
            case 0x10: return (long)reader.Int();
            case 0x12: return reader.Long();
            case 0x13: return reader.Bytes(16).ToArray();
            default: throw new InvalidDataException("An unknown kind of value");
        }
    }

    // LiteDB writes one more millisecond than .NET knows for "never ends".
    private static DateTimeOffset? Time(long ms) =>
        ms > DateTimeOffset.MinValue.ToUnixTimeMilliseconds() && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);
        private readonly ReadOnlySpan<byte> data = data;

        public int At;
        public uint Next;
        public ushort Items;

        public ReadOnlySpan<byte> Bytes(int count)
        {
            var part = data.Slice(At, count);
            At += count;
            return part;
        }

        public void Skip(int count) => Bytes(count);
        public byte Byte() => Bytes(1)[0];
        public ushort UShort() => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));
        public uint UInt() => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));
        public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Bytes(4));
        public long Long() => BinaryPrimitives.ReadInt64LittleEndian(Bytes(8));
        public string Text(int length) => Strict.GetString(Bytes(length));
        public Address Address() => new(UInt(), UShort());

        public string Name()
        {
            var name = Text(data[At..].IndexOf((byte)0));
            At++;
            return name;
        }
    }
}
