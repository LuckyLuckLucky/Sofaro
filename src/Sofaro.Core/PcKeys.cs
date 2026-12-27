namespace Sofaro.Core;

/// <summary>A key by its place on the keyboard, as games ask for it, or a button of the mouse. Scan is the number the keyboard itself sends (set 1),
/// Extended the ones that came later, such as the arrows. Mouse: 1 left, 2 right, 3 middle, 4 one notch of the wheel up, 5 down.</summary>
public sealed record PcKey(string Id, string Name, ushort Scan = 0, bool Extended = false, int Mouse = 0);

public static class PcKeys
{
    // The letters are those of an American keyboard. It is the place that counts: what stands on the key can differ.
    public static PcKey[] All => Made.All;

    // Made once for each language, because the names stand in it. One object, exchanged as a whole: the thread that sends the keys reads it too.
    private sealed record Table(Language For, PcKey[] All, Dictionary<string, PcKey> ById);
    private static volatile Table? made;
    private static Table Made
    {
        get
        {
            var language = Say.Now;
            if (made is { } now && ReferenceEquals(now.For, language)) return now;
            var all = Build();
            return made = new(language, all, all.ToDictionary(one => one.Id, StringComparer.Ordinal));
        }
    }

    private static PcKey[] Build() =>
    [
        new("mouse1", Say.It("Left mouse button"), Mouse: 1), new("mouse2", Say.It("Right mouse button"), Mouse: 2), new("mouse3", Say.It("Middle mouse button"), Mouse: 3),
        new("wheelup", Say.It("Mouse wheel up"), Mouse: 4), new("wheeldown", Say.It("Mouse wheel down"), Mouse: 5),
        new("space", Say.It("Space"), 0x39), new("shift", Say.It("Shift"), 0x2A), new("ctrl", Say.It("Ctrl"), 0x1D), new("alt", Say.It("Alt"), 0x38), new("tab", Say.It("Tab"), 0x0F), new("enter", Say.It("Enter"), 0x1C),
        new("esc", Say.It("Esc"), 0x01), new("back", Say.It("Backspace"), 0x0E), new("caps", Say.It("Caps Lock"), 0x3A),
        new("up", Say.It("Arrow up"), 0x48, true), new("down", Say.It("Arrow down"), 0x50, true), new("left", Say.It("Arrow left"), 0x4B, true), new("right", Say.It("Arrow right"), 0x4D, true),
        .. "qwertyuiop".Select((key, i) => Letter(key, 0x10 + i)), .. "asdfghjkl".Select((key, i) => Letter(key, 0x1E + i)), .. "zxcvbnm".Select((key, i) => Letter(key, 0x2C + i)),
        .. "1234567890".Select((key, i) => Letter(key, 0x02 + i)),
        .. Enumerable.Range(1, 12).Select(i => new PcKey($"f{i}", $"F{i}", (ushort)(i <= 10 ? 0x3A + i : 0x4C + i)))
    ];

    public static PcKey? Of(string? id) => id == null ? null : Made.ById.GetValueOrDefault(id);

    private static PcKey Letter(char key, int scan) => new($"{key}", $"{char.ToUpperInvariant(key)}", (ushort)scan);
}
