namespace Sofaro.Integrations.Discs;

/// <summary>Unpacks one block of LZMA as it lies in a .chd: without a header, with the settings that chdman always uses (lc 3, lp 0, pb 2), and with a known length.</summary>
/// <remarks>Own code after the LZMA specification of Igor Pavlov, which is in the public domain.</remarks>
internal ref struct Lzma(ReadOnlySpan<byte> from)
{
    private const int States = 12, Places = 4;
    private readonly ReadOnlySpan<byte> from = from;
    private uint range, code;
    private int at;

    private static ushort[] Even(int count)
    {
        var all = new ushort[count];
        Array.Fill(all, (ushort)1024);
        return all;
    }

    private sealed class Length
    {
        public readonly ushort[] Choice = Even(2), Low = Even(Places << 3), Mid = Even(Places << 3), High = Even(256);
    }

    // Throws InvalidDataException when it is damaged.
    public static void Unpack(ReadOnlySpan<byte> from, Span<byte> to) => new Lzma(from).Run(to);

    private byte Next() => at < from.Length ? from[at++] : throw new InvalidDataException("The block ends too early");

    private void Fill()
    {
        if (range >= 1 << 24) return;
        range <<= 8;
        code = code << 8 | Next();
    }

    private int Bit(ref ushort chance)
    {
        Fill();
        uint bound = (range >> 11) * chance;
        if (code < bound)
        {
            range = bound;
            chance += (ushort)(2048 - chance >> 5);
            return 0;
        }
        range -= bound;
        code -= bound;
        chance -= (ushort)(chance >> 5);
        return 1;
    }

    private int Tree(Span<ushort> chances, int bits)
    {
        int one = 1;
        for (int i = 0; i < bits; i++) one = one << 1 | Bit(ref chances[one]);
        return one - (1 << bits);
    }

    private int Backwards(Span<ushort> chances, int bits)
    {
        int one = 1, value = 0;
        for (int i = 0; i < bits; i++)
        {
            int bit = Bit(ref chances[one]);
            one = one << 1 | bit;
            value |= bit << i;
        }
        return value;
    }

    private int Direct(int bits)
    {
        int value = 0;
        for (; bits > 0; bits--)
        {
            Fill();
            range >>= 1;
            int bit = code >= range ? 1 : 0;
            if (bit != 0) code -= range;
            value = value << 1 | bit;
        }
        return value;
    }

    private int Long(Length length, int place) => Bit(ref length.Choice[0]) == 0 ? Tree(length.Low.AsSpan(place << 3, 8), 3)
        : Bit(ref length.Choice[1]) == 0 ? 8 + Tree(length.Mid.AsSpan(place << 3, 8), 3) : 16 + Tree(length.High, 8);

    private void Run(Span<byte> to)
    {
        if (Next() != 0) throw new InvalidDataException("No block of LZMA");
        range = uint.MaxValue;
        for (int i = 0; i < 4; i++) code = code << 8 | Next();
        ushort[] literal = Even(0x300 << 3), match = Even(States * Places), again = Even(States), first = Even(States), second = Even(States), third = Even(States), brief = Even(States * Places),
            slots = Even(4 * 64), special = Even(128), align = Even(16);
        Length fresh = new(), old = new();
        int state = 0, a = 0, b = 0, c = 0, d = 0;
        for (int done = 0; done < to.Length;)
        {
            int place = done & Places - 1;
            if (Bit(ref match[state * Places + place]) == 0)
            {
                var chances = literal.AsSpan(0x300 * (done > 0 ? to[done - 1] >> 5 : 0), 0x300);
                int one = 1;
                if (state >= 7)
                {
                    int other = to[done - a - 1];
                    do
                    {
                        int wanted = other >> 7 & 1;
                        other <<= 1;
                        int bit = Bit(ref chances[(1 + wanted << 8) + one]);
                        one = one << 1 | bit;
                        if (wanted != bit) break;
                    } while (one < 0x100);
                }
                while (one < 0x100) one = one << 1 | Bit(ref chances[one]);
                to[done++] = (byte)one;
                state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                continue;
            }
            int length;
            if (Bit(ref again[state]) != 0)
            {
                if (done == 0) throw new InvalidDataException("Nothing to repeat");
                if (Bit(ref first[state]) == 0)
                {
                    if (Bit(ref brief[state * Places + place]) == 0)
                    {
                        state = state < 7 ? 9 : 11;
                        to[done] = to[Behind(done, a)];
                        done++;
                        continue;
                    }
                }
                else if (Bit(ref second[state]) == 0) (a, b) = (b, a);
                else if (Bit(ref third[state]) == 0) (a, b, c) = (c, a, b);
                else (a, b, c, d) = (d, a, b, c);
                length = Long(old, place);
                state = state < 7 ? 8 : 11;
            }
            else
            {
                (b, c, d) = (a, b, c);
                length = Long(fresh, place);
                state = state < 7 ? 7 : 10;
                int slot = Tree(slots.AsSpan(Math.Min(length, 3) * 64, 64), 6);
                a = slot;
                if (slot >= 4)
                {
                    int bits = (slot >> 1) - 1;
                    a = (2 | slot & 1) << bits;
                    a += slot < 14 ? Backwards(special.AsSpan(a - slot), bits) : (Direct(bits - 4) << 4) + Backwards(align, 4);
                }
                if (a == -1) throw new InvalidDataException("The block ends too early");
            }
            int back = Behind(done, a);
            for (length += 2; length > 0 && done < to.Length; length--) to[done++] = to[back++];
        }
    }

    private static int Behind(int done, int far) => far >= 0 && far < done ? done - far - 1 : throw new InvalidDataException("It points before its beginning");
}
